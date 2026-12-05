"""Builds the static documentation site from Markdown in docs/pages into docs/site.

Standard library only. Usage:
    python scripts/build-docs.py           build everything
    python scripts/build-docs.py --check   build, then check links and page metadata (non-zero exit on any problem)

Markdown subset: # ## ### headings, paragraphs, "- " and "1. " lists (no nesting), tables, fenced code,
[text](url) links, `code`, **bold**.
"""
import html
import json
import re
import sys
from html.parser import HTMLParser
from pathlib import Path

# Public address (GitHub Pages project site). Canonical links, sitemap.xml, llms.txt and robots.txt use it.
BASE_URL = "https://pithpusher.github.io/backdesk/"
REPO_URL = "https://github.com/pithpusher/backdesk"
VERSION = "0.4.0"

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "docs" / "pages"
OUT = ROOT / "docs" / "site"

# slug, nav label, <title> text, meta description (unique per page)
PAGES = [
    ("index", "Home", "backdesk: Windows MCP Server for AI Agent Computer Use",
     "Open-source Windows MCP server: Codex, Claude Code, and other agents run desktop apps with their own virtual mouse and keyboard while you keep yours."),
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

FONTS = ("https://fonts.googleapis.com/css2?family=Inter:wght@400;500;600&family=JetBrains+Mono:wght@400;500"
         "&family=Lilita+One&display=swap")

# Link green is darker than the brand #26a200 (3.4:1 on white) to reach AA 4.5:1 for text.
CSS = """\
:root{--forest:#122314;--ink:#273f2b;--moss:#3e5b43;--neon:#68ef3f;--neon-hover:#32d200;--active:#26a200;--link:#1f7a00;--mint:#e7f9dd;--paper:#f2f5eb;--sage:#b7bda5;--muted:#7e8371;--body:#30322a;--rule:#d9deca;--fog:#dcdfe3;--display:"Lilita One",Impact,"Arial Narrow",sans-serif;--sans:Inter,system-ui,-apple-system,"Segoe UI",Arial,sans-serif;--mono:"JetBrains Mono",ui-monospace,"Cascadia Mono",Consolas,monospace}
*{box-sizing:border-box}
html{-webkit-text-size-adjust:100%}
body{margin:0;background:#fff;color:var(--body);font:400 1rem/1.6 var(--sans);overflow-x:hidden}
a{color:var(--link);text-decoration:underline;text-underline-offset:.15em;transition:color .2s}
a:hover{color:var(--ink)}
a:focus-visible,summary:focus-visible{outline:2px solid #2563eb;outline-offset:2px;box-shadow:0 0 0 4px var(--neon)}
.skip{position:absolute;left:-999px;top:0;background:#fff;color:var(--ink);padding:.5rem 1rem;border:2px solid var(--ink)}
.skip:focus{left:0;z-index:10}
header{background:var(--forest);padding:16px 40px 8px}
.capsule{display:flex;align-items:center;justify-content:space-between;gap:16px;max-width:1280px;margin:0 auto;padding:12px 16px 12px 32px;border-radius:40px;background:rgba(255,255,255,.08)}
.brand{display:inline-flex;align-items:center;gap:.5rem;flex:none;font-weight:600;font-size:1.25rem;color:#fff;text-decoration:none}
.brand:hover{color:var(--neon)}
.brand svg{width:1.6rem;height:1.6rem;color:var(--neon)}
nav{min-width:0}
nav ul{list-style:none;margin:0;padding:0;display:flex;flex-wrap:wrap;justify-content:flex-end;gap:2px 2px}
nav a{display:block;padding:6px 10px;border-radius:20px;color:#fff;font-weight:500;font-size:.875rem;text-decoration:none;white-space:nowrap}
nav a:hover{color:var(--neon)}
nav a[aria-current=page]{color:#fff;background:rgba(255,255,255,.12)}
nav a[aria-current=page]::before{content:"";display:inline-block;width:6px;height:6px;margin-right:6px;border-radius:50%;background:var(--neon);vertical-align:middle}
.hero{position:relative;overflow:hidden;background:var(--forest);color:#fff;text-align:center;padding:96px 40px 128px}
.hero .in{position:relative;z-index:1;max-width:800px;margin:0 auto}
.hero h1{font-size:clamp(2.5rem,7vw,5rem);margin:0 0 24px;color:#fff}
.hero h1 span{color:var(--neon)}
.hero p{max-width:640px;margin:0 auto 32px;color:var(--fog);font-size:1.125rem;line-height:1.5}
.hero p a{color:#fff}
.hero p a:hover{color:var(--neon)}
.cta{display:flex;flex-wrap:wrap;justify-content:center;gap:16px}
.btn{display:inline-flex;align-items:center;justify-content:center;height:48px;padding:12px 20px;border-radius:28px;font:500 1rem/1.5 var(--sans);letter-spacing:-.001em;text-decoration:none;transition:background-color .2s,color .2s}
.btn.lead{background:var(--neon);color:var(--ink)}
.btn.lead:hover{background:var(--neon-hover);color:var(--ink)}
.btn.glass{background:rgba(255,255,255,.12);color:#fff;backdrop-filter:blur(24px)}
.btn.glass:hover{background:rgba(255,255,255,.2);color:#fff}
.ring{position:absolute;z-index:0;top:60px;right:-340px;width:680px;height:680px;pointer-events:none}
main{max-width:848px;margin:0 auto;padding:48px 24px 96px;color:var(--ink)}
h1,h2{font-family:var(--display);font-weight:400;text-transform:uppercase;line-height:.9;letter-spacing:-.01em;color:var(--ink)}
h1{font-size:clamp(2.25rem,6vw,3.5rem);margin:32px 0 24px}
h2{font-size:clamp(1.75rem,4vw,2.5rem);margin:80px 0 24px}
h3{font:600 1.25rem/1.3 var(--sans);letter-spacing:-.0125em;color:var(--ink);margin:40px 0 12px}
main>p:first-of-type{font-size:1.125rem}
main li{margin:.25rem 0}
code,pre{font-family:var(--mono);font-size:.875em}
code{background:var(--paper);padding:.1em .35em;border-radius:6px}
pre{background:var(--forest);color:var(--mint);padding:20px 24px;overflow-x:auto;border-radius:16px}
pre code{background:none;color:inherit;padding:0}
blockquote{margin:24px 0;padding:16px 24px;background:var(--paper);border-radius:8px;border-left:4px solid var(--neon)}
.tablewrap{overflow-x:auto;margin:24px 0}
table{border-collapse:collapse;min-width:100%}
th,td{border:1px solid var(--rule);padding:10px 14px;text-align:left;vertical-align:top}
th{background:var(--paper);color:var(--ink);font-weight:600}
footer{background:var(--forest);color:#fff;padding:64px 40px 96px}
footer .in{max-width:800px;margin:0 auto}
footer .label{margin:0 0 16px;color:var(--neon);font-size:.875rem;font-weight:500;letter-spacing:.143em;text-transform:uppercase}
footer p{margin:0}
footer a{color:#fff}
footer a:hover{color:var(--neon)}
@media (max-width:900px){
header{padding:12px 16px 8px}
.capsule{flex-direction:column;align-items:stretch;gap:8px;padding:12px 12px 8px 20px;border-radius:28px}
nav ul{flex-wrap:nowrap;justify-content:flex-start;overflow-x:auto;padding-bottom:4px}
.hero{padding:64px 20px 80px}
.ring{width:420px;height:420px;right:-200px;top:20px;opacity:.3}
main{padding:32px 20px 64px}
h2{margin-top:56px}
footer{padding:48px 20px 72px}
}
@media (max-width:1200px){.ring{opacity:.45}}
@media (prefers-reduced-motion:reduce){*{transition:none!important}}
"""

# Grainy ring sculpture: olive torus, off-center dark cavity, forest shadow, low-opacity noise.
HERO_ART = (
    '<svg class="ring" viewBox="0 0 680 680" aria-hidden="true" focusable="false"><defs>'
    '<radialGradient id="rg" cx=".38" cy=".32" r=".8"><stop offset="0" stop-color="#e9ecd9"/>'
    '<stop offset=".5" stop-color="#b7bda5"/><stop offset="1" stop-color="#5c6650"/></radialGradient>'
    '<radialGradient id="cv" cx=".6" cy=".35" r=".75"><stop offset="0" stop-color="#1b3a1f"/>'
    '<stop offset="1" stop-color="#050b06"/></radialGradient>'
    '<filter id="bl" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="28"/></filter>'
    '<filter id="gr"><feTurbulence type="fractalNoise" baseFrequency=".9" numOctaves="3" stitchTiles="stitch"/>'
    '<feColorMatrix type="saturate" values="0"/></filter>'
    '<clipPath id="cp"><circle cx="340" cy="340" r="320"/></clipPath></defs>'
    '<circle cx="360" cy="380" r="320" fill="#050b06" opacity=".7" filter="url(#bl)"/>'
    '<circle cx="340" cy="340" r="320" fill="url(#rg)"/>'
    '<ellipse cx="300" cy="400" rx="150" ry="135" fill="#050b06" opacity=".35" filter="url(#bl)"/>'
    '<ellipse cx="300" cy="390" rx="140" ry="125" fill="url(#cv)"/>'
    '<rect width="680" height="680" filter="url(#gr)" opacity=".28" clip-path="url(#cp)" style="mix-blend-mode:multiply"/>'
    '</svg>')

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


def page_url(slug):
    # The home page's address is the folder, the URL people share; index.html is the same file.
    return BASE_URL if slug == "index" else f"{BASE_URL}{slug}.html"


def link(prefix, slug):
    return (prefix or "./") if slug == "index" else f"{prefix}{slug}.html"


def jsonld(slug, title, desc):
    site, app = BASE_URL + "#website", BASE_URL + "#software"
    if slug == "index":
        lic = "https://www.apache.org/licenses/LICENSE-2.0"
        graph = [
            {"@type": "WebSite", "@id": site, "url": BASE_URL, "name": "backdesk", "description": desc, "inLanguage": "en"},
            {"@type": "SoftwareApplication", "@id": app, "name": "backdesk", "url": BASE_URL, "description": desc,
             "applicationCategory": "DeveloperApplication", "operatingSystem": "Windows 11", "softwareVersion": VERSION,
             "license": lic, "installUrl": page_url("install"), "sameAs": REPO_URL},
            {"@type": "SoftwareSourceCode", "@id": BASE_URL + "#source", "name": "backdesk", "codeRepository": REPO_URL,
             "programmingLanguage": "C#", "runtimePlatform": ".NET", "license": lic, "targetProduct": {"@id": app}},
            {"@type": "WebPage", "@id": BASE_URL + "#webpage", "url": BASE_URL, "name": title,
             "isPartOf": {"@id": site}, "about": {"@id": app}},
        ]
    else:
        label = next(lbl for s, lbl, _, _ in PAGES if s == slug)
        graph = [
            {"@type": "BreadcrumbList", "itemListElement": [
                {"@type": "ListItem", "position": 1, "name": "Home", "item": BASE_URL},
                {"@type": "ListItem", "position": 2, "name": label, "item": page_url(slug)}]},
            {"@type": "TechArticle", "headline": title, "description": desc, "url": page_url(slug),
             "mainEntityOfPage": page_url(slug), "inLanguage": "en", "isPartOf": {"@id": site}, "about": {"@id": app}},
        ]
    data = json.dumps({"@context": "https://schema.org", "@graph": graph}, ensure_ascii=False).replace("<", "\\u003c")
    return f'<script type="application/ld+json">{data}</script>'


def page_html(slug, title, desc, body, prefix="", canonical=None, noindex=False):
    cur = ' aria-current="page"'
    nav = "".join(
        f'<li><a href="{link(prefix, s)}"{cur if s == slug else ""}>{esc(label)}</a></li>'
        for s, label, _, _ in PAGES)
    head = [
        '<meta charset="utf-8">',
        '<meta name="viewport" content="width=device-width, initial-scale=1">',
        f"<title>{esc(title)}</title>",
        f'<meta name="description" content="{esc(desc)}">',
        '<meta name="color-scheme" content="light">',
        '<link rel="preconnect" href="https://fonts.googleapis.com">',
        '<link rel="preconnect" href="https://fonts.gstatic.com" crossorigin>',
        f'<link rel="stylesheet" href="{FONTS}">',
        f'<meta property="og:title" content="{esc(title)}">',
        f'<meta property="og:description" content="{esc(desc)}">',
        '<meta property="og:type" content="website">',
    ]
    if canonical:
        head += [f'<link rel="canonical" href="{canonical}">', f'<meta property="og:url" content="{canonical}">',
                 f'<link rel="alternate" type="text/plain" href="{slug}.txt">', jsonld(slug, title, desc)]
    if noindex:
        head.append('<meta name="robots" content="noindex">')
    head.append(f'<link rel="stylesheet" href="{prefix}style.css">')
    hero = ""
    m = slug == "index" and re.match(r"(<h1[^>]*>)(.*?)</h1>\n(<p>.*?</p>)\n?(.*)", body, re.S)
    if m:  # the home page opens with a hero built from the Markdown h1 and first paragraph
        h1_open, h1_text, lead, body = m.groups()
        h1_text = re.sub(r"((?:Without|With) .+)$", r"<span>\1</span>", h1_text)
        hero = (f'<section class="hero">{HERO_ART}<div class="in">{h1_open}{h1_text}</h1>\n{lead}\n'
                f'<div class="cta"><a class="btn lead" href="{prefix}install.html">Install</a>'
                f'<a class="btn glass" href="{prefix}limitations.html">Read the limitations</a></div></div></section>\n')
    return (f'<!doctype html>\n<html lang="en">\n<head>\n{chr(10).join(head)}\n</head>\n<body>\n'
            f'<a class="skip" href="#main">Skip to content</a>\n'
            f'<header><div class="capsule"><a class="brand" href="{link(prefix, 'index')}">{MARK}<span>backdesk</span></a>\n'
            f'<nav aria-label="Documentation"><ul>{nav}</ul></nav></div></header>\n'
            f'{hero}<main id="main">\n{body}\n</main>\n'
            f'<footer><div class="in"><p class="label">Prerelease</p>'
            f'<p>backdesk {VERSION}, prerelease. Licensed under Apache-2.0. Tested on one Windows 11 Home machine. '
            f'See <a href="{prefix}limitations.html">limitations</a>.</p></div></footer>\n</body>\n</html>\n')


def plain(md, url):
    t = re.sub(r"\[([^\]]+)\]\(([^)\s]+)\)",
               lambda m: f"{m.group(1)} ({m.group(2) if re.match(r'https?:', m.group(2)) else BASE_URL + m.group(2)})", md)
    return url + "\n\n" + t.replace("**", "")


def build():
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "style.css").write_text(CSS, encoding="utf-8")
    for slug, _, title, desc in PAGES:
        md = (SRC / f"{slug}.md").read_text(encoding="utf-8")
        url = page_url(slug)
        (OUT / f"{slug}.html").write_text(page_html(slug, title, desc, render(md), canonical=url), encoding="utf-8")
        (OUT / f"{slug}.txt").write_text(plain(md, url), encoding="utf-8")
    body = render("# Page not found\n\nThis page does not exist. Start from the [home page](" + BASE_URL + ") or use the links above.")
    (OUT / "404.html").write_text(page_html("", "Page not found | backdesk", "The page was not found.", body,
                                            prefix=BASE_URL, noindex=True), encoding="utf-8")
    urls = "".join(f"  <url><loc>{page_url(s)}</loc></url>\n" for s, *_ in PAGES)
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
        f"Version {VERSION}, prerelease. Install: irm https://raw.githubusercontent.com/pithpusher/backdesk/main/scripts/install.ps1 | iex. Tested on one Windows 11 Home machine. Source: https://github.com/pithpusher/backdesk\n\n"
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
        self.alternate = ""
        self.in_ld = False
        self.ld = ""

    def handle_starttag(self, tag, attrs):
        a = dict(attrs)
        if tag == "script" and a.get("type") == "application/ld+json":
            self.in_ld = True
        if tag == "link" and a.get("rel") == "alternate" and a.get("type") == "text/plain":
            self.alternate = a.get("href", "")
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
        if tag == "script":
            self.in_ld = False

    def handle_data(self, data):
        if self.title:
            self.title_text += data
        if self.in_ld:
            self.ld += data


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
        if p.canonical != page_url(name[:-len(".html")]):
            errors.append(f"{name}: bad canonical {p.canonical!r}")
        if p.img_without_alt:
            errors.append(f"{name}: img without alt")
        if not (OUT / name.replace(".html", ".txt")).exists():
            errors.append(f"{name}: no .txt twin")
        if p.alternate != name.replace(".html", ".txt"):
            errors.append(f"{name}: text/plain alternate link is {p.alternate!r}")
        try:
            json.loads(p.ld)["@graph"]
        except (ValueError, KeyError, TypeError):
            errors.append(f"{name}: missing or invalid JSON-LD")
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
