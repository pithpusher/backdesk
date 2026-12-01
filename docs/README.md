# Documentation

The documentation is a static site built from Markdown with the Python standard library.

- Sources: `docs/pages/*.md` (one file per page).
- Output: `docs/site/` (HTML, a plain-text copy of each page, `style.css`, `404.html`, `sitemap.xml`, `robots.txt`, `llms.txt`). It is generated. Do not edit it by hand.
- Build: `python scripts/build-docs.py`
- Build and check: `python scripts/build-docs.py --check`. It fails if an internal link does not resolve, or if a page lacks exactly one h1, a title, a meta description or a canonical link.

## Address and deploy

`BASE_URL` at the top of `scripts/build-docs.py` is `https://pithpusher.github.io/backdesk/`. Canonical links, `sitemap.xml`, `llms.txt`, `robots.txt` and the plain-text copies are generated from it. If the site moves (for example to a custom domain), change `BASE_URL` and build again.

`.github/workflows/pages.yml` builds the site with `--check` on every push to `main` that touches `docs/` or the builder, and deploys `docs/site` to GitHub Pages.

## robots.txt only works at a host root

Crawlers read `robots.txt` only from the root of a host (`https://example.org/robots.txt`). If the site is served from a subpath, such as a GitHub Pages project site at `<owner>.github.io/<repo>/`, the file is not at the root and crawlers will ignore it. It takes effect on a custom domain or a user site. The sitemap can still live in a subpath, and you can submit it to a search engine's webmaster tools.

`robots.txt` allows all crawlers, including OAI-SearchBot. The line for GPTBot (OpenAI's training crawler) is commented out. That choice is the owner's. Edit the text in `scripts/build-docs.py`.

## Other notes

- No JavaScript is needed to read any page. There are no external fonts or CDNs.
- The site has no structured data. Google's software application markup needs a rating or a review, and none exist.
- `404.html` uses absolute links built from `BASE_URL`, because a host can serve it from any path.
