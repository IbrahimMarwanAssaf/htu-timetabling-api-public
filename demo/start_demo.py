"""Start the demo copy: a fresh copy of the development database with the four test accounts, its own API and its own page.

    python demo/start_demo.py                a fresh copy, so every rehearsal starts the same
    python demo/start_demo.py --hide-names   instructor names become 'Demo Alfa', ... (use this for an audience)
    python demo/start_demo.py --keep         keep the demo copy as it was left
    python demo/start_demo.py --build        build the API from the current code first

Opens http://test.localhost:5174. Ctrl+C stops both. The development database is only read; only htu_demo is replaced.
"""
import argparse
import http.cookiejar
import json
import os
import shutil
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
API, WEB = ROOT / "htu-timetabling-api", ROOT / "htu-timetabling" / "frontend"
BUILD = API / "artifacts" / "bin" / "demo"
CONTAINER, SOURCE, DEMO = "htu-timetabling-pg", "htu_timetabling", "htu_demo"
API_PORT, WEB_PORT = 5291, 5174
PAGE = f"http://test.localhost:{WEB_PORT}"


# For --hide-names. Words, not "Instructor 01": that is how the AI assistant writes its codes (D-70), and it finds names by their letters.
DEMO_NAMES = ("Alfa Bravo Charlie Delta Echo Foxtrot Golf Hotel India Juliett Kilo Lima Mike November Oscar Papa Quebec Romeo Sierra "
              "Tango Uniform Victor Whiskey Xray Yankee Zulu Amber Cedar Coral Falcon Garnet Indigo Jasper Linden Maple Nova Onyx "
              "Opal Pearl Quartz Ruby Saffron Topaz Violet Willow").split()


def values(path):
    lines = path.read_text(encoding="utf-8").splitlines()
    return dict(line.strip().split("=", 1) for line in lines if "=" in line and not line.startswith("#"))


def psql(database, *statements):
    command = ["docker", "exec", CONTAINER, "psql", "-U", "htu", "-d", database, "-v", "ON_ERROR_STOP=1", "-qAt"]
    for s in statements:
        command += ["-c", s]
    return subprocess.run(command, check=True, capture_output=True, text=True).stdout.strip()


def fresh_copy(hide_names):
    psql("postgres", f"DROP DATABASE IF EXISTS {DEMO}", f"CREATE DATABASE {DEMO}")
    copy = f"set -o pipefail; pg_dump -U htu -d {SOURCE} -Fc | pg_restore -U htu -d {DEMO} --exit-on-error"
    subprocess.run(["docker", "exec", CONTAINER, "bash", "-c", copy], check=True)
    psql(DEMO, "DELETE FROM users")   # the real accounts don't belong in a demo
    if hide_names:
        psql(DEMO, "DELETE FROM instructor_aliases",
             f"UPDATE instructors i SET name = 'Demo ' || coalesce(w[n.r], w[1 + n.r % {len(DEMO_NAMES)}] || ' ' || w[1 + n.r / {len(DEMO_NAMES)}]) "
             f"FROM (SELECT ARRAY['{"','".join(DEMO_NAMES)}'] AS w) words, (SELECT id, (row_number() OVER (ORDER BY id))::int AS r FROM instructors) n WHERE n.id = i.id")


class Client:
    def __init__(self):
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.token = None

    def call(self, path, body=None):
        headers = {"Content-Type": "application/json"}
        if self.token:
            headers["X-XSRF-TOKEN"] = self.token
        data = None if body is None else json.dumps(body).encode()
        with self.opener.open(urllib.request.Request(f"http://localhost:{API_PORT}/api{path}", data, headers), timeout=30) as r:
            text = r.read().decode()
            return json.loads(text) if text else None


def add_accounts(password):
    """The Dean, instructor and student. The instructor is the one with the most sections in the published timetable,
    or in all versions while nothing is published."""
    c = Client()
    c.call("/auth/login", {"userName": "test-admin", "password": password})
    c.token = c.call("/auth/antiforgery")["token"]
    teacher = psql(DEMO, "SELECT a.instructor_id FROM assignments a JOIN timetable_versions v ON v.id = a.version_id "
                         "WHERE a.instructor_id IS NOT NULL GROUP BY 1 ORDER BY count(*) FILTER (WHERE v.status = 4) DESC, count(*) DESC, 1 LIMIT 1")
    c.call("/accounts", {"userName": "test-dean", "password": password, "role": "Dean"})
    c.call("/accounts", {"userName": "test-student", "password": password, "role": "Student"})
    if teacher:
        c.call("/accounts", {"userName": "test-instructor", "password": password, "role": "Instructor", "instructorId": int(teacher)})
    else:
        print("No timetable has an instructor: test-instructor was not created.")


def wait_for(url):
    for _ in range(60):
        try:
            return urllib.request.urlopen(url, timeout=5).status
        except urllib.error.HTTPError as e:
            return e.code   # 401 = the API answers, nobody is signed in
        except OSError:
            time.sleep(0.5)
    sys.exit(f"{url} doesn't answer.")


def main():
    p = argparse.ArgumentParser(description="Start the demo copy on " + PAGE)
    p.add_argument("--keep", action="store_true", help="keep the demo copy as it was left")
    p.add_argument("--hide-names", action="store_true", help="show names such as 'Demo Alfa' instead of real names")
    p.add_argument("--build", action="store_true", help="build the API from the current code first")
    a = p.parse_args()
    if a.keep and a.hide_names:
        p.error("--hide-names needs a fresh copy; leave out --keep.")
    for port in (API_PORT, WEB_PORT):
        with socket.socket() as s:
            if s.connect_ex(("127.0.0.1", port)) == 0:
                sys.exit(f"Port {port} is in use. Is the demo already running?")

    password = values(API / ".env.fe-test.local")["HTU_TEST_PASSWORD"]
    database_password = values(API / ".env.local")["HTU_PG_PASSWORD"]
    if a.build or not BUILD.exists():
        subprocess.run(["dotnet", "publish", "src/Timetabling.Api", "-c", "Release", "--artifacts-path", str(API / "artifacts"),
                        "-o", str(BUILD), "-v", "q"], cwd=API, check=True)
    env = dict(os.environ, ASPNETCORE_ENVIRONMENT="Development", ASPNETCORE_URLS=f"http://localhost:{API_PORT}",
               ConnectionStrings__Timetabling=f"Host=localhost;Port=5435;Database={DEMO};Username=htu;Password={database_password}")
    exe = str(BUILD / "Timetabling.Api.exe")
    if not a.keep:
        print("Copying the development database ...")
        fresh_copy(a.hide_names)
        subprocess.run([exe, "create-admin", "test-admin"], cwd=BUILD, env=dict(env, HTU_ADMIN_PASSWORD=password),
                       check=True, stdout=subprocess.DEVNULL)

    running = []
    try:
        running.append(subprocess.Popen([exe], cwd=BUILD, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))
        wait_for(f"http://localhost:{API_PORT}/api/auth/me")
        if not a.keep:
            add_accounts(password)
        vite = [shutil.which("node"), "node_modules/vite/bin/vite.js", "--host", "localhost", "--port", str(WEB_PORT), "--strictPort"]
        running.append(subprocess.Popen(vite, cwd=WEB, env=dict(os.environ, VITE_API_PROXY=f"http://localhost:{API_PORT}",
                                                             VITE_DATA_SOURCE="api", VITE_API_BASE_URL="/api"),   # no .env.local needed
                                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL))
        wait_for(f"http://localhost:{WEB_PORT}/")
        print(f"Demo ready: {PAGE}\nAccounts: test-admin, test-dean, test-instructor, test-student. "
              "Password: htu-timetabling-api/.env.fe-test.local\nCtrl+C stops the demo.", flush=True)
        while all(r.poll() is None for r in running):
            time.sleep(1)
        sys.exit("One of the two servers stopped.")
    except KeyboardInterrupt:
        print("Demo stopped.")
    finally:
        for r in running:
            r.terminate()


if __name__ == "__main__":
    main()
