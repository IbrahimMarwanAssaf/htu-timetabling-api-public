"""Reads the tables from the EF Core model snapshot and draws the parts of the ER diagram, so the pictures follow the code."""
import re

from draw import FILL, Canvas, route, text_width

TYPES = {"integer": "int", "integer[]": "int[]", "bigint": "bigint", "boolean": "bool", "uuid": "uuid",
         "double precision": "double", "timestamp with time zone": "timestamptz", "time without time zone": "time"}


class Model:
    """tables: {table: ({column: [type, nullable, key, points to]}, {property: column})}; rels: foreign keys."""

    def __init__(self, path):
        text = open(path, encoding="utf-8-sig").read()
        self.tables, entity, rels = {}, {}, []
        for p in re.split(r'\n            modelBuilder\.Entity\("', text)[1:]:
            name = p.split('"')[0]
            props = re.findall(r'b\.(?:Property|PrimitiveCollection)<(\S+?)>\("(\w+)"\)(.*?);', p, re.S)
            if not props:
                rels.append((name, p))
                continue
            table = re.search(r'b\.ToTable\("(\w+)"', p)[1]
            entity[name] = table
            key = re.findall(r'"(\w+)"', re.search(r'b\.HasKey\((.*?)\)', p)[1])
            cols, prop = {}, {}
            for clr, n, rest in props:
                if "HasColumnName" not in rest:            # the "identity column" line repeats the key
                    continue
                col = re.search(r'HasColumnName\("(\w+)"', rest)[1]
                typ = re.search(r'HasColumnType\("([^"]+)"', rest)[1]
                null = n not in key and (clr.endswith("?") or (clr == "string" and "IsRequired" not in rest))
                prop[n] = col
                cols[col] = [TYPES.get(typ, "text" if "char" in typ else typ), null, n in key, None]
            self.tables[table] = (cols, prop)
        self.rels = []                                      # child, fk column, parent, nullable, one-to-one
        for name, p in rels:
            t = entity[name]
            for parent, kind, args, rest in re.findall(
                    r'b\.HasOne\("([^"]+)", ?(?:null|"\w+")\)\s*\.With(Many|One)\([^)]*\)\s*\.HasForeignKey\((.*?)\)(.*?);', p, re.S):
                col = self.tables[t][1][re.findall(r'"(\w+)"', args)[-1]]
                self.tables[t][0][col][3] = entity[parent]
                self.rels.append((t, col, entity[parent], self.tables[t][0][col][1], kind == "One"))
            if "OwnsOne" in p:
                self.tables[t][0]["provenance_* (4 columns)"] = ["", True, False, None]


ROW, HEAD = 18, 26


class Er:
    """full: {table: (x, y, w)}; lines: {(child, fk column): route options}. A foreign key to another picture's table
    has no line; its type column names that table."""

    def __init__(self, model, name, title, w, h, full, lines):
        self.m, self.name, self.full = model, name, full
        c = self.c = Canvas(name, title, w, h)
        for t, (x, y, tw) in full.items():
            cols = model.tables[t][0]
            th = HEAD + len(cols) * ROW + 6
            c.boxes[t] = (x, y, tw, th)
            c.rect(x, y, tw, th, FILL["white"], rx=3)
            c.rect(x, y, tw, HEAD, FILL["blue"], rx=3)
            c.text(x + tw / 2, y + 18, t, 13.5, True)
            for i, (k, (typ, null, pk, fk)) in enumerate(cols.items()):
                yy = y + HEAD + 15 + i * ROW
                c.text(x + 6, yy, "PK" if pk else "FK" if fk else "", 10.5, True, "start", "#52606D")
                c.text(x + 27, yy, k, 12.5, pk, "start")
                kind = (f"to {fk}" if fk and fk not in full else typ) + ("?" if null and typ else "")
                if pk and fk:
                    kind += ", FK"
                c.text(x + tw - 6, yy, kind, 11.5, False, "end", "#52606D")
                if 27 + text_width(k, 12.5, pk) + text_width(kind, 11.5) + 10 > tw:
                    c.problems.append(f"{t}.{k} is too narrow")
        self.drawn = [r for r in model.rels if r[0] in full and r[2] in full]
        for child, col, parent, null, one in self.drawn:
            if (child, col) not in lines:
                c.problems.append(f"no line for {child}.{col} -> {parent}")
                continue
            o = dict(lines[child, col])
            pts = o.pop("pts", None) or route(c.boxes[child], c.boxes[parent], **o)
            c.path(pts, head=False, owners=(child, parent, ""))
            self.end(pts[0], pts[1], "0..1" if one else "*")
            self.end(pts[-1], pts[-2], "0..1" if null else "1")

    def end(self, p, q, s):
        if p[0] == q[0]:
            self.c.text(p[0] + 4, p[1] + (14 if q[1] > p[1] else -5), s, 12.5, True, "start")
        else:
            right = q[0] > p[0]
            self.c.text(p[0] + (4 if right else -4), p[1] - 4, s, 12.5, True, "start" if right else "end")

    def mermaid(self):
        out = ["erDiagram"]
        for t in self.full:
            out.append(f"    {t} {{")
            for k, (typ, null, pk, fk) in self.m.tables[t][0].items():
                if k.startswith("provenance_*"):
                    out.append('        text provenance "4 columns - file, sheet, cell, time"')
                    continue
                words = ([f"to {fk}"] if fk and fk not in self.full else []) + (["nullable"] if null else [])
                keys = ", ".join((["PK"] if pk else []) + (["FK"] if fk else []))
                out.append(f"        {typ.replace('[]', '_array')} {k} {keys}".rstrip() + (f' "{", ".join(words)}"' if words else ""))
            out.append("    }")
        for child, col, parent, null, one in self.drawn:
            out.append(f"    {parent} {'|o' if null else '||'}--{'o|' if one else 'o{'} {child} : {col}")
        return "\n".join(out)
