"""Builds the static documentation site from Markdown in docs/pages into docs/site.

Standard library only. Usage:
    python scripts/build-docs.py           build everything
    python scripts/build-docs.py --check   build, then check links and page metadata (non-zero exit on any problem)

Markdown subset: # ## ### headings, paragraphs, "- " and "1. " lists (no nesting), tables, fenced code,
[text](url) links, `code`, **bold**.
"""
import html
import re
import sys
from html.parser import HTMLParser
from pathlib import Path

# Public address (GitHub Pages project site). Canonical links, sitemap.xml, llms.txt and robots.txt use it.
BASE_URL = "https://pithpusher.github.io/backdesk/"

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "docs" / "pages"
OUT = ROOT / "docs" / "site"

# slug, nav label, <title> text, meta description (unique per page)
PAGES = [
    ("index", "Home", "backdesk: Run Windows Desktop Apps for an AI Agent on a Hidden Desktop",
     "backdesk is a local Windows worker that lets an MCP client operate desktop apps on a separate hidden desktop while you keep your keyboard, mouse and monitors."),
    ("install", "Install", "Install backdesk and Run backdesk Doctor on Windows",
     "Download or build backdesk, run backdesk doctor to check the machine, and run a first session from the command line."),
    ("codex-setup", "Codex Setup", "Use Codex With a Background Windows Desktop Over MCP",
     "Register backdesk as a stdio MCP server in the Codex config file or with codex mcp add. Status of the real Codex client run is stated on the page."),
    ("claude-setup", "Claude Setup", "Set up backdesk in Claude Code and Claude Desktop",
     "Add backdesk to Claude Code with claude mcp add or .mcp.json, and to Claude Desktop through claude_desktop_config.json."),
    ("windows-home", "Windows Home", "Background Desktop Automation on Windows 11 Home",
     "What works on Windows 11 Home and why Remote Desktop child sessions, Windows Sandbox and the Hyper-V role are not available there, with Microsoft sources."),
    ("isolation-options", "Isolation Options", "Hidden Desktop, RDP Child Session or VM: Isolation Options Compared",
     "Tradeoffs between a hidden Win32 desktop, an RDP child session and a virtual machine or second PC, and which of them backdesk implements today."),
    ("permissions-privacy", "Permissions and Privacy", "backdesk Permissions, Leases, Data Retention and Takeover",
     "How backdesk authorizes apps, how input leases work, what is stored and for how long, why isolation is not a sandbox, and how takeover works."),
    ("recovery", "Recovery", "backdesk Error Codes, Recovery Behavior and Troubleshooting",
     "Failure codes, what backdesk does on cancel, disconnect, daemon crash, black frames and capture timeouts, and a troubleshooting table."),
    ("api", "API", "backdesk Operations Reference: Arguments, Receipts and Errors",
     "Every backdesk operation with its arguments, plus the receipt and error shapes returned over the CLI and MCP."),
    ("benchmarks", "Benchmarks", "backdesk Benchmarks: Method, Hardware, Latency and Host Isolation Run",
     "One measured run on one Windows 11 Home machine: method, sample sizes, latency percentiles, host isolation counters, idle use. No competitor comparison was run."),
    ("examples", "Examples", "backdesk Examples: Fixture Form, 7-Zip, LibreOffice Calc and Untested Patterns",
     "A fixture form workflow with real output, the 7-Zip and LibreOffice Calc scripts with what was verified, and untested sketches for other kinds of work."),
    ("limitations", "Limitations", "backdesk Limitations and Untested Configurations",
     "What backdesk cannot do today: input limits, apps that may not respond, elevated windows, untested Windows editions, and the list of things not yet run."),
    ("compare", "Compare", "backdesk Compared With Other Windows Computer-Use Projects",
     "Reported complaints about computer use on Windows mapped to requirements and tests, and a neutral feature table for six other projects, with their claims labelled as theirs."),
    ("cli-anything", "With CLI-Anything", "Use backdesk With CLI-Anything: Engine-Level CLIs Plus GUI Automation on Windows",
     "How backdesk and CLI-Anything fit together: use a CLI-Anything tool when one covers the step, and backdesk for GUI-only steps and apps with no tool. Includes a routing rule for agents."),
    ("roadmap", "Roadmap", "backdesk Roadmap: Planned Features That Are Not Built",
     "Follow-on features after the first verified release, each with the benefit, prerequisites and a test. None of them is built."),
    ("release-process", "Release Process", "backdesk Release Process: Version, Tag, Draft Release, Checksums",
     "The steps from a version bump to a published release: changelog, tag, CI draft release, checksum verification, publish."),
]

CSS = """\
:root{--bg:#fff;--fg:#1b1f23;--muted:#4b5563;--link:#0b5cad;--line:#c9d1d9;--code:#f1f3f5;--accent:#0b5cad;--warn:#fff4d6}
@media (prefers-color-scheme:dark){:root{--bg:#14171a;--fg:#e8eaed;--muted:#aab2bd;--link:#8ab4f8;--line:#3a4048;--code:#22272d;--accent:#8ab4f8;--warn:#3a3220}}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--fg);font:1rem/1.6 system-ui,-apple-system,"Segoe UI",sans-serif}
a{color:var(--link)}
a:focus-visible,summary:focus-visible{outline:3px solid var(--accent);outline-offset:2px}
.skip{position:absolute;left:-999px;top:0;background:var(--bg);color:var(--fg);padding:.5rem 1rem;border:2px solid var(--accent)}
.skip:focus{left:0;z-index:10}
header,main,footer{max-width:52rem;margin:0 auto;padding:0 1rem}
header{padding-top:1rem;padding-bottom:.5rem;border-bottom:1px solid var(--line)}
.brand{display:inline-flex;align-items:center;gap:.5rem;font-weight:700;font-size:1.25rem;color:var(--fg);text-decoration:none}
.brand svg{width:1.6rem;height:1.6rem}
nav ul{list-style:none;margin:.5rem 0 0;padding:0;display:flex;flex-wrap:wrap;gap:.25rem 1rem}
nav a[aria-current=page]{color:var(--fg);font-weight:700;text-decoration:none}
h1{font-size:1.9rem;line-height:1.25;margin:1.5rem 0 .75rem}
h2{font-size:1.35rem;margin:2rem 0 .5rem}
h3{font-size:1.1rem;margin:1.5rem 0 .5rem}
main>p:first-of-type{font-size:1.1rem}
code,pre{font-family:ui-monospace,"Cascadia Mono",Consolas,monospace;font-size:.9em}
code{background:var(--code);padding:.1em .3em;border-radius:3px}
pre{background:var(--code);padding:.75rem 1rem;overflow-x:auto;border-radius:4px;border:1px solid var(--line)}
pre code{background:none;padding:0}
.tablewrap{overflow-x:auto}
table{border-collapse:collapse;margin:1rem 0;min-width:100%}
th,td{border:1px solid var(--line);padding:.4rem .6rem;text-align:left;vertical-align:top}
th{background:var(--code)}
footer{margin-top:3rem;padding-top:1rem;padding-bottom:2rem;border-top:1px solid var(--line);color:var(--muted);font-size:.9rem}
"""

MARK = ('<svg viewBox="0 0 32 32" aria-hidden="true" focusable="false"><rect x="2" y="4" width="28" height="18" rx="2" '
        'fill="none" stroke="currentColor" stroke-width="2.5"/><path d="M8 28h16M16 22v6" stroke="currentColor" '
        'stroke-width="2.5" fill="none"/><rect x="8" y="9" width="9" height="8" fill="currentColor"/></svg>')


def esc(s):
    return html.escape(s, quote=True)


def inline(s):
    out = []
    for i, part in enumerate(re.split(r"(`[^`]+`)", s)):
        if i % 2:
            out.append("<code>" + esc(part[1:-1]) + "</code>")
            continue
        part = esc(part)
        part = re.sub(r"\[([^\]]+)\]\(([^)\s]+)\)", r'<a href="\2">\1</a>', part)
        part = re.sub(r"\*\*(.+?)\*\*", r"<strong>\1</strong>", part)
        out.append(part)
    return "".join(out)


def slugify(s):
    return re.sub(r"[^a-z0-9]+", "-", s.lower()).strip("-")


def cells(line):
    return [c.strip() for c in line.strip().strip("|").split("|")]


def render(md):
    lines = md.splitlines()
    out, i = [], 0
    while i < len(lines):
        ln = lines[i]
        if not ln.strip():
            i += 1
        elif ln.startswith("```"):
            buf = []
            i += 1
            while i < len(lines) and not lines[i].startswith("```"):
                buf.append(lines[i])
                i += 1
            i += 1
            out.append("<pre><code>" + esc("\n".join(buf)) + "</code></pre>")
        elif ln.startswith("#"):
            m = re.match(r"(#{1,3}) (.+)", ln)
            n, text = len(m.group(1)), m.group(2).strip()
            out.append(f'<h{n} id="{slugify(text)}">{inline(text)}</h{n}>')
            i += 1
        elif ln.startswith("|"):
            rows = []
            while i < len(lines) and lines[i].startswith("|"):
                rows.append(lines[i])
                i += 1
            head, body = cells(rows[0]), [cells(r) for r in rows[2:]]
            t = "<div class=\"tablewrap\"><table><thead><tr>" + "".join(f'<th scope="col">{inline(c)}</th>' for c in head) + "</tr></thead><tbody>"
            for r in body:
                t += "<tr>" + "".join(f"<td>{inline(c)}</td>" for c in r) + "</tr>"
            out.append(t + "</tbody></table></div>")
        elif re.match(r"(- |\d+\. )", ln):
            tag = "ul" if ln.startswith("- ") else "ol"
            items = []
            while i < len(lines) and re.match(r"(- |\d+\. )", lines[i]):
                items.append(re.sub(r"^(- |\d+\. )", "", lines[i]))
                i += 1
            start = re.match(r"(\d+)\.", ln)
            tag_open = f'<ol start="{start.group(1)}">' if start and start.group(1) != "1" else f"<{tag}>"
            out.append(tag_open + "".join(f"<li>{inline(x)}</li>" for x in items) + f"</{tag}>")
        else:
            buf = []
            while i < len(lines) and lines[i].strip() and not re.match(r"(#|```|\||- |\d+\. )", lines[i]):
                buf.append(lines[i].strip())
                i += 1
            out.append("<p>" + inline(" ".join(buf)) + "</p>")
    return "\n".join(out)


def page_html(slug, title, desc, body, prefix="", canonical=None, noindex=False):
    cur = ' aria-current="page"'
    nav = "".join(
        f'<li><a href="{prefix}{s}.html"{cur if s == slug else ""}>{esc(label)}</a></li>'
        for s, label, _, _ in PAGES)
    head = [
        '<meta charset="utf-8">',
        '<meta name="viewport" content="width=device-width, initial-scale=1">',
        f"<title>{esc(title)}</title>",
        f'<meta name="description" content="{esc(desc)}">',
        '<meta name="color-scheme" content="light dark">',
        f'<meta property="og:title" content="{esc(title)}">',
        f'<meta property="og:description" content="{esc(desc)}">',
        '<meta property="og:type" content="website">',
    ]
    if canonical:
        head += [f'<link rel="canonical" href="{canonical}">', f'<meta property="og:url" content="{canonical}">']
    if noindex:
        head.append('<meta name="robots" content="noindex">')
    head.append(f'<link rel="stylesheet" href="{prefix}style.css">')
    return (f'<!doctype html>\n<html lang="en">\n<head>\n{chr(10).join(head)}\n</head>\n<body>\n'
            f'<a class="skip" href="#main">Skip to content</a>\n'
            f'<header><a class="brand" href="{prefix}index.html">{MARK}<span>backdesk</span></a>\n'
            f'<nav aria-label="Documentation"><ul>{nav}</ul></nav></header>\n'
            f'<main id="main">\n{body}\n</main>\n'
            f'<footer><p>backdesk 0.1.0, prerelease. Licensed under Apache-2.0. Tested on one Windows 11 Home machine. '
            f'See <a href="{prefix}limitations.html">limitations</a>.</p></footer>\n</body>\n</html>\n')


def plain(md, url):
    t = re.sub(r"\[([^\]]+)\]\(([^)\s]+)\)",
               lambda m: f"{m.group(1)} ({m.group(2) if re.match(r'https?:', m.group(2)) else BASE_URL + m.group(2)})", md)
    return url + "\n\n" + t.replace("**", "")


def build():
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "style.css").write_text(CSS, encoding="utf-8")
    for slug, _, title, desc in PAGES:
        md = (SRC / f"{slug}.md").read_text(encoding="utf-8")
        url = BASE_URL + f"{slug}.html"
        (OUT / f"{slug}.html").write_text(page_html(slug, title, desc, render(md), canonical=url), encoding="utf-8")
        (OUT / f"{slug}.txt").write_text(plain(md, url), encoding="utf-8")
    body = render("# Page not found\n\nThis page does not exist. Start from the [home page](" + BASE_URL + "index.html) or use the links above.")
    (OUT / "404.html").write_text(page_html("", "Page not found | backdesk", "The page was not found.", body,
                                            prefix=BASE_URL, noindex=True), encoding="utf-8")
    urls = "".join(f"  <url><loc>{BASE_URL}{s}.html</loc></url>\n" for s, *_ in PAGES)
    (OUT / "sitemap.xml").write_text('<?xml version="1.0" encoding="UTF-8"?>\n'
                                     '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n' + urls + "</urlset>\n", encoding="utf-8")
    (OUT / "robots.txt").write_text(
        "# Takes effect only when served from a host root. See docs/README.md.\n"
        "User-agent: *\nAllow: /\n\n"
        "User-agent: OAI-SearchBot\nAllow: /\n\n"
        "# GPTBot is OpenAI's training crawler. Owner's choice: uncomment one of the next two lines.\n"
        "# User-agent: GPTBot\n# Allow: /\n# Disallow: /\n\n"
        f"Sitemap: {BASE_URL}sitemap.xml\n", encoding="utf-8")
    # llms.txt (llmstxt.org): a Markdown index for AI answer engines, pointing at the plain-text copies.
    links = "".join(f"- [{label}]({BASE_URL}{s}.txt): {desc}\n" for s, label, _, desc in PAGES)
    (OUT / "llms.txt").write_text(
        "# backdesk\n\n> " + PAGES[0][3] + "\n\n"
        "Version 0.1.0, prerelease. Install: irm https://raw.githubusercontent.com/pithpusher/backdesk/main/scripts/install.ps1 | iex. Tested on one Windows 11 Home machine. Source: https://github.com/pithpusher/backdesk\n\n"
        "## Docs\n\n" + links, encoding="utf-8")


class Probe(HTMLParser):
    def __init__(self):
        super().__init__()
        self.h1 = 0
        self.title = False
        self.title_text = ""
        self.desc = ""
        self.canonical = ""
        self.hrefs = []
        self.ids = set()
        self.img_without_alt = 0

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag == "h1":
            self.h1 += 1
        if tag == "title":
            self.title = True
        if tag == "meta" and a.get("name") == "description":
            self.desc = a.get("content", "")
        if tag == "link" and a.get("rel") == "canonical":
            self.canonical = a.get("href", "")
        if tag == "img" and "alt" not in a:
            self.img_without_alt += 1
        if tag == "a" and "href" in a:
            self.hrefs.append(a["href"])
        if "id" in a:
            self.ids.add(a["id"])

    def handle_endtag(self, tag):
        if tag == "title":
            self.title = False

    def handle_data(self, data):
        if self.title:
            self.title_text += data


def check():
    errors, probes = [], {}
    for slug, *_ in PAGES:
        f = OUT / f"{slug}.html"
        p = Probe()
        p.feed(f.read_text(encoding="utf-8"))
        probes[f.name] = p
    descs = [p.desc for p in probes.values()]
    if len(set(descs)) != len(descs):
        errors.append("duplicate meta descriptions")
    for name, p in probes.items():
        if p.h1 != 1:
            errors.append(f"{name}: {p.h1} h1 elements")
        if not p.title_text.strip():
            errors.append(f"{name}: no title")
        if not p.desc.strip():
            errors.append(f"{name}: no meta description")
        if not p.canonical.startswith(BASE_URL) or not p.canonical.endswith(name):
            errors.append(f"{name}: bad canonical {p.canonical!r}")
        if p.img_without_alt:
            errors.append(f"{name}: img without alt")
        if not (OUT / name.replace(".html", ".txt")).exists():
            errors.append(f"{name}: no .txt twin")
        for h in p.hrefs:
            if re.match(r"(https?:|mailto:)", h):
                continue
            target, _, frag = h.partition("#")
            target = target or name
            if not (OUT / target).exists():
                errors.append(f"{name}: broken link {h}")
            elif frag and target in probes and frag not in probes[target].ids:
                errors.append(f"{name}: missing anchor {h}")
    for extra in ("404.html", "sitemap.xml", "robots.txt", "llms.txt", "style.css"):
        if not (OUT / extra).exists():
            errors.append(f"missing {extra}")
    for e in errors:
        print("CHECK FAILED:", e)
    print(f"checked {len(probes)} pages, {len(errors)} problem(s)")
    return 1 if errors else 0


if __name__ == "__main__":
    build()
    print(f"built {len(PAGES)} pages into {OUT}")
    sys.exit(check() if "--check" in sys.argv else 0)
