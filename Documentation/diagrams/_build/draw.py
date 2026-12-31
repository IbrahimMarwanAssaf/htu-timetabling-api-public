"""Small drawing library for the pictures in Documentation/diagrams.

One description gives two results: an SVG file (for Word and print) and the Mermaid text (for the Markdown files).
Only the Python standard library is needed. PyMuPDF, if installed, gives exact text widths for the layout checks.
"""
from html import escape

try:
    import pymupdf
    _fonts = {False: pymupdf.Font("helv"), True: pymupdf.Font("hebo")}

    def text_width(s, size, bold=False):
        return _fonts[bold].text_length(s, size)
except ImportError:
    def text_width(s, size, bold=False):
        return len(s) * size * (0.56 if bold else 0.52)

FONT = "Arial, Helvetica, sans-serif"
INK, LINE = "#1F2933", "#3E4C59"
FILL = {"blue": "#E6EFFA", "green": "#E6F4EA", "amber": "#FFF3D6", "grey": "#F1F3F5", "red": "#FBE7E4", "white": "#FFFFFF", "violet": "#EFEAF8"}


def wrap(text, width, size, bold=False):
    out = []
    for part in text.split("\n"):
        line = ""
        for word in part.split(" "):
            trial = f"{line} {word}".strip()
            if line and text_width(trial, size, bold) > width:
                out.append(line)
                line = word
            else:
                line = trial
        out.append(line)
    return out


class Canvas:
    def __init__(self, name, title, w, h):
        self.name, self.title, self.w, self.h = name, title, w, h
        self.back, self.lines, self.front = [], [], []
        self.boxes, self.labels, self.segments, self.problems = {}, [], [], []

    def rect(self, x, y, w, h, fill, rx=4, dash=False, layer=None, stroke=LINE, sw=1.2):
        d = ' stroke-dasharray="6 4"' if dash else ""
        (self.front if layer is None else layer).append(
            f'<rect x="{x:g}" y="{y:g}" width="{w:g}" height="{h:g}" rx="{rx:g}" fill="{fill}" stroke="{stroke}" stroke-width="{sw:g}"{d}/>')

    def text(self, x, y, s, size=14, bold=False, anchor="middle", color=INK, italic=False, layer=None):
        a = (' font-weight="bold"' if bold else "") + (' font-style="italic"' if italic else "")
        (self.front if layer is None else layer).append(
            f'<text x="{x:g}" y="{y:g}" font-family="{FONT}" font-size="{size:g}" text-anchor="{anchor}" fill="{color}"{a}>{escape(s)}</text>')

    def path(self, pts, dash=False, head=True, owners=()):
        pts = [p for i, p in enumerate(pts) if i == 0 or p != pts[i - 1]]
        for a, b in zip(pts, pts[1:]):
            self.segments.append((a, b, owners))
        d = ' stroke-dasharray="6 4"' if dash else ""
        self.lines.append(f'<polyline points="{" ".join(f"{x:g},{y:g}" for x, y in pts)}" fill="none" stroke="{LINE}" stroke-width="1.4"{d}/>')
        if head:
            (x0, y0), (x, y) = pts[-2], pts[-1]
            n = ((x - x0) ** 2 + (y - y0) ** 2) ** .5
            ux, uy = (x - x0) / n, (y - y0) / n
            p = [(x, y), (x - 10 * ux - 4.5 * uy, y - 10 * uy + 4.5 * ux), (x - 10 * ux + 4.5 * uy, y - 10 * uy - 4.5 * ux)]
            self.lines.append(f'<polygon points="{" ".join(f"{a:.1f},{b:.1f}" for a, b in p)}" fill="{LINE}"/>')

    def label(self, x, y, text, size=13, width=None, align="middle"):
        """Text with a white background; (x, y) is its centre."""
        ls = wrap(text, width or 10 ** 6, size)
        w, h = max(text_width(s, size) for s in ls) + 8, len(ls) * (size + 3) + 2
        if align == "start":
            x += w / 2
        if align == "end":
            x -= w / 2
        self.front.append(f'<rect x="{x - w / 2:g}" y="{y - h / 2:g}" width="{w:g}" height="{h:g}" fill="#FFFFFF"/>')
        for i, s in enumerate(ls):
            self.text(x, y - h / 2 + size + i * (size + 3), s, size)
        self.labels.append((text, x - w / 2, y - h / 2, w, h))

    def check(self):
        out = list(self.problems)
        hit = lambda a, b, m=0: a[0] + m < b[0] + b[2] and b[0] + m < a[0] + a[2] and a[1] + m < b[1] + b[3] and b[1] + m < a[1] + a[3]
        boxes = list(self.boxes.items())
        for i, (n, b) in enumerate(boxes):
            if b[0] < 0 or b[1] < 0 or b[0] + b[2] > self.w or b[1] + b[3] > self.h:
                out.append(f"box {n} leaves the page")
            out += [f"boxes {n} and {m} overlap" for m, c in boxes[i + 1:] if hit(b, c)]
        for i, (t, *r) in enumerate(self.labels):
            if r[0] < 0 or r[1] < 0 or r[0] + r[2] > self.w or r[1] + r[3] > self.h:
                out.append(f"label '{t}' leaves the page")
            out += [f"label '{t}' covers box {n}" for n, b in boxes if hit(r, b, 1)]
            out += [f"labels '{t}' and '{u}' overlap" for u, *q in self.labels[i + 1:] if hit(r, q, 1)]
        for a, b, owners in self.segments:
            r = (min(a[0], b[0]), min(a[1], b[1]), abs(a[0] - b[0]) or .1, abs(a[1] - b[1]) or .1)
            out += [f"line {owners} crosses box {n}" for n, c in boxes if n not in owners and hit(r, c)]
            out += [f"line {owners} {a}-{b} runs through the label '{t}'" for t, *q in self.labels
                    if owners and hit(r, q, 2) and t not in owners]
        return out

    def svg(self):
        body = "\n".join(self.back + self.lines + self.front)
        return (f'<svg xmlns="http://www.w3.org/2000/svg" width="{self.w:g}" height="{self.h:g}" viewBox="0 0 {self.w:g} {self.h:g}" role="img">\n'
                f'<title>{escape(self.title)}</title>\n<rect width="{self.w:g}" height="{self.h:g}" fill="#FFFFFF"/>\n{body}\n</svg>\n')


SIDE = {"l": (-1, 0), "r": (1, 0), "t": (0, -1), "b": (0, 1)}


def route(a, b, sa, sb, oa=None, ob=None, mid=None):
    """Right-angled line between two rectangles (x, y, w, h), leaving side sa and entering side sb."""
    def at(r, s, o):
        x, y, w, h = r
        o = .5 if o is None else o
        return {"l": (x, y + h * o), "r": (x + w, y + h * o), "t": (x + w * o, y), "b": (x + w * o, y + h)}[s]
    p, q = at(a, sa, oa), at(b, sb, ob)
    ha, hb = sa in "lr", sb in "lr"
    k = 1 if ha else 0
    if ha == hb and ob is None:                       # facing sides: a straight line where the two overlap
        lo, hi = max(a[k], b[k]), min(a[k] + a[k + 2], b[k] + b[k + 2])
        c = p[k] if oa is not None else (lo + hi) / 2
        if lo + 4 <= c <= hi - 4:
            p, q = ((p[0], c), (q[0], c)) if ha else ((c, p[1]), (c, q[1]))
            if mid is None:
                return [p, q]
    if ha and hb:
        m = mid if mid is not None else (p[0] + q[0]) / 2
        pts = [p, (m, p[1]), (m, q[1]), q]
    elif not ha and not hb:
        m = mid if mid is not None else (p[1] + q[1]) / 2
        pts = [p, (p[0], m), (q[0], m), q]
    elif ha:
        pts = [p, (q[0], p[1]), q]
    else:
        pts = [p, (p[0], q[1]), q]
    out = [pts[0]]
    for i in range(1, len(pts)):
        if pts[i] != out[-1]:
            out.append(pts[i])
    return out


class Flow:
    """Boxes and arrows at given places. kind: 'flow' or 'state' (decides the Mermaid form)."""

    def __init__(self, name, title, w, h, kind="flow", direction="TB"):
        self.c, self.kind, self.direction = Canvas(name, title, w, h), kind, direction
        self.name, self.nodes, self.edges, self.groups = name, {}, [], []

    def group(self, label, x, y, w, h, members, fill="white"):
        self.c.rect(x, y, w, h, FILL[fill], rx=8, dash=True, layer=self.c.back, stroke="#7B8794", sw=1)
        self.c.text(x + 10, y + 19, label, 14, True, "start", "#52606D", layer=self.c.back)
        self.groups.append((label, members))
        return self

    def node(self, id, x, y, w, h, text, fill="blue", shape="box", size=14, head=True):
        c = self.c
        c.boxes[id] = (x, y, w, h)
        self.nodes[id] = (text, shape)
        if shape in ("start", "end"):
            r = w / 2
            c.front.append(f'<circle cx="{x + r:g}" cy="{y + r:g}" r="{r:g}" fill="{INK if shape == "start" else "#FFFFFF"}" stroke="{INK}" stroke-width="1.6"/>')
            if shape == "end":
                c.front.append(f'<circle cx="{x + r:g}" cy="{y + r:g}" r="{r - 4:g}" fill="{INK}"/>')
            return self
        if shape == "diamond":
            c.front.append(f'<polygon points="{x + w / 2:g},{y:g} {x + w:g},{y + h / 2:g} {x + w / 2:g},{y + h:g} {x:g},{y + h / 2:g}" fill="{FILL[fill]}" stroke="{LINE}" stroke-width="1.2"/>')
        elif shape == "db":
            e = 9
            c.front.append(f'<path d="M{x:g},{y + e:g} A{w / 2:g},{e} 0 0 1 {x + w:g},{y + e:g} V{y + h - e:g} A{w / 2:g},{e} 0 0 1 {x:g},{y + h - e:g} Z" fill="{FILL[fill]}" stroke="{LINE}" stroke-width="1.2"/>')
            c.front.append(f'<path d="M{x:g},{y + e:g} A{w / 2:g},{e} 0 0 0 {x + w:g},{y + e:g}" fill="none" stroke="{LINE}" stroke-width="1.2"/>')
        else:
            c.rect(x, y, w, h, FILL[fill], rx=18 if shape == "round" else 4, dash=shape == "dashed")
        parts = text.split("\n")
        inner = w - 12 if shape != "diamond" else w * .74
        ls = []
        for i, part in enumerate(parts):
            b = head and i == 0 and len(parts) > 1
            s = size if b or not (head and len(parts) > 1) else size - 1
            ls += [(t, b, s) for t in wrap(part, inner, s, b)]
        total = sum(s + 4 for _, _, s in ls)
        if total > h - 4 - (9 if shape == "db" else 0):
            c.problems.append(f"text of {id} is too high for its box ({total} > {h - 4})")
        cy = y + (h - total) / 2 + (5 if shape == "db" else 0)
        for t, b, s in ls:
            if text_width(t, s, b) > inner + 4:
                c.problems.append(f"text '{t}' is too wide for {id}")
            cy += s + 4
            c.text(x + w / 2, cy - 5, t, s, b)
        return self

    def edge(self, a, b, label="", sa="b", sb="t", oa=None, ob=None, mid=None, dash=False, both=False, lw=170, at=None, pts=None, dx=0, dy=0):
        c = self.c
        pts = pts or route(c.boxes[a], c.boxes[b], sa, sb, oa, ob, mid)
        c.path(pts, dash, owners=(a, b, label))
        if both:
            c.path(list(reversed(pts)), dash, owners=(a, b, label))
        self.edges.append((a, b, label, dash, both))
        if label:
            if at is None:
                s = max(zip(pts, pts[1:]), key=lambda s: abs(s[0][0] - s[1][0]) + abs(s[0][1] - s[1][1]))
                at = ((s[0][0] + s[1][0]) / 2, (s[0][1] + s[1][1]) / 2)
            c.label(at[0] + dx, at[1] + dy, label, width=lw)
        return self

    def mermaid(self):
        q = lambda s: s.replace('"', "'").replace("\n", "<br/>")
        if self.kind == "state":
            out = ["stateDiagram-v2", f"    direction {self.direction}"]
            for id, (t, shape) in self.nodes.items():
                if shape not in ("start", "end"):
                    out.append(f'    state "{q(t)}" as {id}')
            name = lambda id: "[*]" if self.nodes[id][1] in ("start", "end") else id
            for a, b, l, _, _ in self.edges:
                out.append(f"    {name(a)} --> {name(b)}" + (f" : {q(l).replace(':', ' -').replace(';', ',')}" if l else ""))
            return "\n".join(out)
        form = {"box": '["{}"]', "dashed": '["{}"]', "round": '(["{}"])', "diamond": '{{"{}"}}', "db": '[("{}")]', "start": '(("{}"))', "end": '((("{}")))'}
        out, grouped = [f"flowchart {self.direction}"], {m for _, ms in self.groups for m in ms}
        line = lambda id: id + form[self.nodes[id][1]].replace("{{", "{").replace("}}", "}").replace("{}", q(self.nodes[id][0]) or " ", 1) \
            if self.nodes[id][1] != "diamond" else f'{id}{{"{q(self.nodes[id][0])}"}}'
        for i, (label, members) in enumerate(self.groups):
            out += [f'    subgraph g{i}["{q(label)}"]'] + [f"        {line(m)}" for m in members] + ["    end"]
        out += [f"    {line(id)}" for id in self.nodes if id not in grouped]
        for a, b, l, dash, both in self.edges:
            arrow = ("<-.->" if both else "-.->") if dash else ("<-->" if both else "-->")
            out.append(f"    {a} {arrow}" + (f'|"{q(l)}"| ' if l else " ") + b)
        return "\n".join(out)


class Sequence:
    def __init__(self, name, title, people, w=900, margin=85, size=13):
        self.name, self.title, self.people, self.w, self.size = name, title, people, w, size
        self.x = {p[0]: margin + i * (w - 2 * margin) / (len(people) - 1) for i, p in enumerate(people)}
        self.items, self.gap = [], (w - 2 * margin) / (len(people) - 1)

    def add(self, *items):
        self.items += items
        return self

    def canvas(self):
        s, box = self.size, min(self.gap - 14, 165)
        c = Canvas(self.name, self.title, self.w, 10)
        y, frames, stack, deep = 72, [], [], 0
        for it in self.items:
            kind = it[0]
            if kind in ("msg", "back"):
                _, a, b, text = it
                xa, xb = self.x[a], self.x[b]
                if a == b:
                    right = xa + 250 < self.w
                    ls = wrap(text, 190 if right else 190, s)
                    h = max(len(ls) * (s + 3), 22)
                    y += 8
                    d = 1 if right else -1
                    c.path([(xa, y), (xa + 26 * d, y), (xa + 26 * d, y + h), (xa + 1 * d, y + h)], kind == "back")
                    tw = max(text_width(t, s) for t in ls)
                    c.front.append(f'<rect x="{xa + 31 if right else xa - 35 - tw:g}" y="{y - 1:g}" width="{tw + 6:g}" height="{len(ls) * (s + 3) + 3:g}" fill="#FFFFFF"/>')
                    for i, t in enumerate(ls):
                        c.text(xa + 34 * d, y + s - 1 + i * (s + 3), t, s, anchor="start" if right else "end")
                    if (xa + 34 + tw > self.w) if right else (xa - 34 - tw < 0):
                        c.problems.append(f"'{text}' leaves the page")
                    y += h + 14
                else:
                    ls = wrap(text, abs(xa - xb) - 22, s)
                    tw, m = max(text_width(t, s) for t in ls), (xa + xb) / 2
                    if tw > abs(xa - xb) - 12:
                        c.problems.append(f"'{text}' is too wide")
                    c.front.append(f'<rect x="{m - tw / 2 - 3:g}" y="{y:g}" width="{tw + 6:g}" height="{len(ls) * (s + 3) + 1:g}" fill="#FFFFFF"/>')
                    for t in ls:
                        y += s + 3
                        c.text(m, y - 3, t, s)
                    y += 6
                    c.path([(xa, y), (xb, y)], kind == "back")
                    y += 14
            elif kind == "note":
                _, a, b, text = it
                x0, x1 = min(self.x[a], self.x[b]) - 70, max(self.x[a], self.x[b]) + 70
                ls = wrap(text, x1 - x0 - 16, s)
                h = len(ls) * (s + 3) + 10
                c.rect(x0, y, x1 - x0, h, FILL["amber"], rx=2)
                for i, t in enumerate(ls):
                    c.text((x0 + x1) / 2, y + s + 4 + i * (s + 3), t, s)
                    if text_width(t, s) > x1 - x0 - 8:
                        c.problems.append(f"note '{t}' is too wide")
                y += h + 12
            elif kind in ("loop", "alt", "opt"):
                deep += 1
                stack.append([kind, it[1], y, deep, []])
                y += 30
            elif kind == "else":
                stack[-1][4].append((y, it[1]))
                y += 26
            elif kind == "end":
                f = stack.pop()
                frames.append((*f, y))
                deep -= 1
                y += 12
        c.h = y + 6
        for p, label in self.people:
            c.lines.insert(0, f'<line x1="{self.x[p]:g}" y1="50" x2="{self.x[p]:g}" y2="{c.h - 4:g}" stroke="#9AA5B1" stroke-width="1" stroke-dasharray="4 4"/>')
            c.rect(self.x[p] - box / 2, 8, box, 46, FILL["blue"])
            c.boxes[p] = (self.x[p] - box / 2, 8, box, 46)
            ls = wrap(label, box - 6, 13.5, True)
            if len(ls) > 2 or max(text_width(t, 13.5, True) for t in ls) > box - 4:
                c.problems.append(f"name {label} does not fit")
            for i, t in enumerate(ls):
                c.text(self.x[p], 8 + 23 + 5 - (len(ls) - 1) * 8 + i * 16, t, 13.5, True)
        for kind, text, y0, d, elses, y1 in frames:
            x0, x1 = 2 + d * 5, self.w - 2 - d * 5
            c.rect(x0, y0, x1 - x0, y1 - y0, "none", rx=0, layer=c.lines, stroke="#7B8794", sw=1.1)
            for yy, t in [(y0, f"{kind}  [{text}]")] + [(a, f"else  [{b}]") for a, b in elses]:
                if yy != y0:
                    c.lines.append(f'<line x1="{x0}" y1="{yy:g}" x2="{x1}" y2="{yy:g}" stroke="#7B8794" stroke-width="1.1" stroke-dasharray="6 4"/>')
                tw = text_width(t, 13, True) + 14
                c.rect(x0, yy, tw, 20, FILL["grey"], rx=0, stroke="#7B8794", sw=1)
                c.text(x0 + 7, yy + 15, t, 13, True, "start")
        return c

    def mermaid(self):
        q = lambda s: s.replace("\n", "<br/>").replace(";", ",").replace("#", "no. ")
        out = ["sequenceDiagram"] + [f"    participant {p} as {q(l)}" for p, l in self.people]
        d = 1
        for it in self.items:
            if it[0] in ("end", "else"):
                d -= 1
            pad = "    " * d
            if it[0] == "msg":
                out.append(f"{pad}{it[1]}->>{it[2]}: {q(it[3])}")
            elif it[0] == "back":
                out.append(f"{pad}{it[1]}-->>{it[2]}: {q(it[3])}")
            elif it[0] == "note":
                out.append(f"{pad}Note over {it[1]}" + (f",{it[2]}" if it[2] != it[1] else "") + f": {q(it[3])}")
            elif it[0] == "end":
                out.append(f"{pad}end")
            else:
                out.append(f"{pad}{it[0]} {q(it[1])}")
            if it[0] in ("loop", "alt", "opt", "else"):
                d += 1
        return "\n".join(out)
