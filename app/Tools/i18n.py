#!/usr/bin/env python3
"""Translation keys for PhotoMerge.

    i18n.py wrap  FILE...   wrap user-facing string literals in L(...)   (one-off helper)
    i18n.py keys            every key the sources look up, as JSON, to stdout
    i18n.py check           every key has a Chinese entry with the same placeholders

A key is the runtime value of the literal inside L(...) with each top-level
interpolation replaced by {0}, {1}, ... in order — exactly what LString builds.
Lf("...") keys are the format string itself.
"""
import json, re, sys
from pathlib import Path

APP = Path(__file__).resolve().parent.parent
SOURCES = APP / "Sources"
ZH = APP / "Resources" / "zh-Hans.json"

# ---------------------------------------------------------------- tokenizer

class Lit:
    """A string literal: [start, end) in the source, its pieces, raw text."""
    def __init__(self, start, end, pieces, multiline, raw):
        self.start, self.end, self.pieces, self.multiline, self.raw = start, end, pieces, multiline, raw
    # pieces: list of ("text", str_escaped) | ("interp", start, end) — interp spans are code


def skip_ws_comments(src, i):
    return i


def parse_literal(src, i):
    """src[i] starts a literal ('"' or '"""' or '#'). Returns Lit."""
    start = i
    hashes = 0
    while src[i] == "#":
        hashes += 1; i += 1
    raw = hashes > 0
    multiline = src.startswith('"""', i)
    q = '"""' if multiline else '"'
    i += len(q)
    close = q + "#" * hashes
    esc = "\\" + "#" * hashes
    pieces, buf = [], []
    while True:
        if src.startswith(close, i):
            pieces.append(("text", "".join(buf)))
            return Lit(start, i + len(close), pieces, multiline, raw)
        if src.startswith(esc, i):
            j = i + len(esc)
            if src[j] == "(":
                pieces.append(("text", "".join(buf))); buf = []
                k = j + 1; depth = 1
                while depth:
                    c = src[k]
                    if c == '"' or (c == "#" and src[k:].lstrip("#").startswith('"')):
                        k = parse_literal(src, k).end; continue
                    if c == "(": depth += 1
                    elif c == ")": depth -= 1
                    k += 1
                pieces.append(("interp", j + 1, k - 1))
                i = k; continue
            # an ordinary escape: keep it as written, decoded later
            if src[j] == "u":
                k = src.index("}", j)
                buf.append(src[i:k + 1]); i = k + 1; continue
            buf.append(src[i:j + 1]); i = j + 1; continue
        buf.append(src[i]); i += 1


def literals(src):
    """Every top-level literal, skipping comments."""
    out, i, n = [], 0, len(src)
    while i < n:
        c = src[i]
        if src.startswith("//", i):
            i = src.find("\n", i); i = n if i < 0 else i; continue
        if src.startswith("/*", i):
            i = src.find("*/", i) + 2; continue
        if c == '"' or (c == "#" and re.match(r'#+"', src[i:])):
            lit = parse_literal(src, i); out.append(lit); i = lit.end; continue
        i += 1
    return out

# ---------------------------------------------------------------- values

ESC = {"n": "\n", "t": "\t", '"': '"', "\\": "\\", "'": "'", "0": "\0", "r": "\r"}

def unescape(s, raw_hashes=0):
    out, i = [], 0
    while i < len(s):
        if s[i] == "\\" and i + 1 < len(s):
            c = s[i + 1]
            if c == "u":
                k = s.index("}", i); out.append(chr(int(s[i + 3:k], 16))); i = k + 1; continue
            if c == "\n":            # line continuation in a multi-line literal
                i += 2; continue
            out.append(ESC.get(c, c)); i += 2; continue
        out.append(s[i]); i += 1
    return "".join(out)


def key_of(src, lit):
    """The runtime key LString builds from this literal."""
    parts, n = [], 0
    for p in lit.pieces:
        if p[0] == "text": parts.append(("t", p[1]))
        else: parts.append(("i", "{%d}" % n)); n += 1
    if lit.multiline:
        # Swift: drop the newline after the opening quotes and before the closing
        # ones, and the closing line's indentation from every line
        body = src[lit.start:lit.end]
        indent = re.search(r'\n([ \t]*)"""#*$', body).group(1)
        text = "".join(v if k == "t" else "\x00%s\x00" % v for k, v in parts)
        assert text.startswith("\n"), "multi-line literal must start on a new line"
        text = text[1:]
        lines = text.split("\n")
        lines[-1] = lines[-1][len(indent):] if lines[-1].strip() == "" else lines[-1]
        assert lines[-1] == "", repr(lines[-1])
        lines = lines[:-1]
        lines = [l[len(indent):] if l.startswith(indent) else l.lstrip(" \t") for l in lines]
        text = "\n".join(lines)
        # a backslash at a line's end joins it to the next
        text = re.sub(r"\\\n", "", text)
        segs = text.split("\x00")
        return "".join(unescape(s) if j % 2 == 0 else s for j, s in enumerate(segs))
    return "".join(unescape(v) if k == "t" else v for k, v in parts)

# ---------------------------------------------------------------- wrap

SKIP_BEFORE = re.compile(
    r"(systemImage:|named:|forKey:|forResource:|withExtension:|\bcase\s|==\s*|!=\s*|hasPrefix\(|hasSuffix\(|contains\(|"
    r"environment\[|setting\(|setSetting\(|prepare\(|\.run\(|debugLog\(|print\(|rawValue:|Notification\.Name\(|"
    r"fileURLWithPath:|appendingPathComponent\(|range\(of:|replacingOccurrences\(of:|with:|bind\(\d+,\s*|"
    r"separatedBy:|dateFormat|fatalError\(|precondition\(|assert\(|scalarInt\(|scalarText\(|scalar\(|"
    r"L\(|Lf\(|Ldyn\(|LocalizedStringKey\(|#selector\(|keyPath|Text\(verbatim:|AppStorage\(|SceneStorage\(|"
    r"id:\s*|\.tag\(|value:\s*|forType:|UTType\(|filenameExtension|pattern:|regex|Regex|\.init\(\"|"
    r"Label\([^\"]*\"[^\"]*\",\s*systemImage)\s*$")
SQL = re.compile(r"\b(SELECT|UPDATE|INSERT|DELETE|CREATE|WHERE|FROM|LIKE| OR |IN \(|IS NULL)\b|\w+\.\w+_\w+|r\.\w+")

def prose(text):
    if "_" in text and " " not in text: return False
    if SQL.search(text): return False
    if re.search(r"^[A-Za-z]+:[A-Za-z]", text): return False      # a metadata tag name
    if text.endswith("/") or text.startswith("/"): return False     # a path
    if re.search(r"^[A-Za-z]+=", text): return False                # an option
    if re.search(r"[A-Za-z]{2,}\s+[A-Za-z]", text): return True
    if re.match(r"^[A-Z][a-z]{2,}", text): return True          # a title word
    if re.match(r"^[A-Z][A-Z\- ]{2,}$", text): return True     # a badge
    if "…" in text and re.search(r"[A-Za-z]{2,}", text): return True
    return False


def wrap_source(src):
    out, last = [], 0
    def emit_lit(lit, inner):
        # recurse into interpolations
        body, pos = [], lit.start
        for p in lit.pieces:
            if p[0] == "interp":
                body.append(src[pos:p[1]]); body.append(wrap_code(p[1], p[2], inner)); pos = p[2]
        body.append(src[pos:lit.end])
        return "".join(body)

    def wrap_code(a, b, inner=False):
        res, cur = [], a
        for lit in literals(src[a:b]):
            s, e = a + lit.start, a + lit.end
            lit2 = parse_literal(src, s)
            res.append(src[cur:s]); res.append(decide(lit2, inner)); cur = e
        res.append(src[cur:b])
        return "".join(res)

    def decide(lit, inside):
        text = "".join(p[1] if p[0] == "text" else "X" for p in lit.pieces)
        line_start = src.rfind("\n", 0, lit.start) + 1
        before = src[line_start:lit.start]
        # a fragment inside a sentence's interpolation is usually English grammar
        # ("ies are", "they stay"), which the Chinese sentence leaves out
        line_end = src.find("\n", lit.end); line_end = len(src) if line_end < 0 else line_end
        line = src[line_start:line_end]
        skip = (lit.raw or not prose(text) or SKIP_BEFORE.search(before) or (inside and not re.match(r"^[A-Z]", text))
                or re.match(r"^\s*(case\b|enum\b|@unknown)", before) and "return" not in before
                or re.search(r"\bvar id\b|\blet id\b", before)
                or "i18n: keep" in line)
        inner = emit_lit(lit, inside or not skip)
        if skip:
            return inner
        if before.rstrip().endswith("Text(") and re.search(r"\*\*|\*[A-Za-z]|\]\(|`", text):
            return "LocalizedStringKey(L(%s))" % inner
        return "L(%s)" % inner

    return wrap_code(0, len(src))

# ---------------------------------------------------------------- keys

FORMATS = set()   # keys used as String(format:) strings
# Looked up by Ldyn at display, not through a literal: the catalog's stored words
# (where a date came from, why a copy was kept) and the panes' and filters' names.
STORED_NOTE = "_stored"

def keys():
    found = {}
    for f in sorted(SOURCES.glob("*.swift")):
        src = f.read_text()
        for lit in all_literals(src):
            before = src[max(0, lit.start - 4):lit.start]
            if re.search(r"(?<![A-Za-z])L\($", before):
                if src[max(0, lit.start - 20):lit.start].endswith("String(format: L("):
                    FORMATS.add(key_of(src, lit))
                found.setdefault(key_of(src, lit), f.name)
            elif before.endswith("Lf("):
                FORMATS.add(key_of(src, lit))
                found.setdefault(key_of(src, lit), f.name)
    return found


def all_literals(src):
    """Literals at any depth, including inside interpolations."""
    out = []
    def walk(a, b):
        for lit in literals(src[a:b]):
            l2 = parse_literal(src, a + lit.start); out.append(l2)
            for p in l2.pieces:
                if p[0] == "interp": walk(p[1], p[2])
    walk(0, len(src))
    return out


PH = re.compile(r"\{\d+\}|%(?:\d+\$)?[-+ #0]*\d*(?:\.\d+)?(?:ll|l|h)?[dfsu@xXeEgG%]")

def check():
    data = json.loads(ZH.read_text()) if ZH.exists() else {"strings": {}}
    zh = data["strings"]
    ks = keys()
    missing = [k for k in ks if k not in zh]
    bad = []
    for k in ks:
        if k in zh:
            fmt = k in FORMATS
            want = sorted(m for m in PH.findall(k) if fmt and not m.startswith("{"))
            got = sorted(m for m in PH.findall(zh[k]) if fmt and not m.startswith("{"))
            extra = set(re.findall(r"\{\d+\}", zh[k])) - set(re.findall(r"\{\d+\}", k))
            if want != got or extra: bad.append((k, zh[k]))
    # stored values and enum names are looked up by Ldyn, not by a literal in L(...)
    unused = [k for k in zh if k not in ks and k not in data.get(STORED_NOTE, [])]
    print(f"{len(ks)} keys, {len(missing)} missing, {len(bad)} with wrong placeholders, {len(unused)} unused")
    for k in missing[:40]: print("  MISSING", repr(k)[:140])
    for k, v in bad[:40]: print("  PLACEHOLDERS", repr(k)[:100], "→", repr(v)[:100])
    for k in unused[:40]: print("  UNUSED", repr(k)[:100])
    return 0 if not missing and not bad and not unused else 1


if __name__ == "__main__":
    cmd = sys.argv[1]
    if cmd == "wrap":
        for f in sys.argv[2:]:
            p = Path(f); s = p.read_text(); t = wrap_source(s)
            if t != s: p.write_text(t); print("wrapped", p.name, t.count("L(") - s.count("L("))
    elif cmd == "keys":
        print(json.dumps(keys(), ensure_ascii=False, indent=1))
    elif cmd == "context":
        # each key with the literal as written, so a translator sees what fills {n}
        out = {}
        for f in sorted(SOURCES.glob("*.swift")):
            src = f.read_text()
            for lit in all_literals(src):
                b = src[max(0, lit.start - 4):lit.start]
                if re.search(r"(?<![A-Za-z])L\($", b) or b.endswith("Lf("):
                    k = key_of(src, lit)
                    if k not in out: out[k] = {"file": f.name, "source": src[lit.start:lit.end]}
        print(json.dumps(out, ensure_ascii=False, indent=1))
    elif cmd == "stored":
        # values the catalog stores in English and the screens show through Ldyn:
        # every prose literal in the files that produce them
        out = {}
        for name in sys.argv[2:]:
            src = (SOURCES / name).read_text()
            for lit in all_literals(src):
                text = "".join(p[1] if p[0] == "text" else "X" for p in lit.pieces)
                if not lit.raw and prose(text) and not SQL.search(text):
                    out.setdefault(key_of(src, lit), name)
        print(json.dumps(out, ensure_ascii=False, indent=1))
    elif cmd == "check":
        sys.exit(check())
