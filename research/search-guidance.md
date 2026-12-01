# Search guidance notes (read 2026-11-23, official pages only; summaries via WebFetch, quotes short)

## Google AI features (https://developers.google.com/search/docs/appearance/ai-features)
- Supporting link needs: indexed + eligible for snippet. "There are no additional technical requirements."
- No special schema or AI text files needed.
- Controls: robots.txt for Googlebot; nosnippet, data-nosnippet, max-snippet, noindex. Google-Extended is for training/grounding in other systems, not Search.
- Allow crawling in robots.txt AND at CDN/host layer.

## robots.txt / sitemap
- robots.txt manages crawl traffic; "not a mechanism for keeping a web page out of Google" -> use noindex. (https://developers.google.com/search/docs/crawling-indexing/robots/intro)
- Must be named robots.txt, at host root, not subdirectory; scope = protocol+host+port; UTF-8; Sitemap line optional, fully-qualified URL. (https://developers.google.com/search/docs/crawling-indexing/robots/create-robots-txt)
- Sitemap: small sites (~500 pages) usually fine without if well linked from home; most useful for large, new-with-few-links sites. (https://developers.google.com/search/docs/crawling-indexing/sitemaps/overview)

## Canonical / title / description
- rel=canonical in head, self-referential on canonical page; absolute URLs recommended; one method only; prefer HTTPS; sitemap = weak signal. (https://developers.google.com/search/docs/crawling-indexing/consolidate-duplicate-urls)
- Title: every page, descriptive+concise, distinct, no keyword stuffing, brand at start/end, first visible h1 prominent. (https://developers.google.com/search/docs/appearance/title-link)
- Meta description: not guaranteed used; no length limit; unique per page. (https://developers.google.com/search/docs/appearance/snippet)

## SoftwareApplication (https://developers.google.com/search/docs/appearance/structured-data/software-app)
- Required: name; offers.price (0 for free); one of aggregateRating or review.
- Recommended: applicationCategory, operatingSystem, offers.priceCurrency (if price>0).
- So for RICH RESULT eligibility, NOT usable without rating/review. Markup without them = no rich result per this page (page does not state a penalty for omitting; UNVERIFIED whether Google still reads it for understanding).
- Must follow general structured data guidelines; violations can cause manual action. AI features page: structured data should match visible text.

## OpenAI crawlers (https://developers.openai.com/api/docs/bots ; platform.openai.com/docs/bots 301s here)
- OAI-SearchBot: surfaces sites in ChatGPT search. UA: `Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36; compatible; OAI-SearchBot/1.4; +https://openai.com/searchbot`. IPs: openai.com/searchbot.json
- GPTBot: training crawl. UA: `Mozilla/5.0 AppleWebKit/537.36 (KHTML, like Gecko); compatible; GPTBot/1.4; +https://openai.com/gptbot`. IPs: openai.com/gptbot.json
- ChatGPT-User: user-initiated fetches; not automatic crawl, not for Search. UA: `Mozilla/5.0 AppleWebKit/537.36 (KHTML, like Gecko); compatible; ChatGPT-User/1.0; +https://openai.com/bot`. Page says "robots.txt rules may not apply".
- Each setting independent; allow OAI-SearchBot + disallow GPTBot is a stated valid combo. Search robots.txt changes take ~24h.
- Page fetched contained NO robots.txt example (summary). Tokens are product tokens: OAI-SearchBot, GPTBot, ChatGPT-User. Any exact lines are my construction, UNVERIFIED as quoted text:
  User-agent: OAI-SearchBot / Allow: /   ; User-agent: GPTBot / (Allow or Disallow: /) per training choice.

## GitHub Pages
- Custom 404: add 404.html (or 404.md with front matter `permalink: /404.html`) at publishing source root. (https://docs.github.com/en/pages/getting-started-with-github-pages/creating-a-custom-404-page-for-your-github-pages-site) Project-site caveat not covered by that page (summary).
- Project site URL: `<owner>.github.io/<repositoryname>`; static hosting. (https://docs.github.com/en/pages/getting-started-with-github-pages/about-github-pages)
- robots.txt/sitemap: about-pages page mentions neither. Search result: jekyll-sitemap plugin generates sitemap; won't override existing sitemap.xml in repo root (https://docs.github.com/en/enterprise/2.14/user/articles/sitemaps-for-github-pages - OLD Enterprise 2.14 page, treat as dated).
- Inference (UNVERIFIED in GH docs, follows from Google host-root rule): at <owner>.github.io/<repo>/ a robots.txt in the repo is not at host root, so crawlers ignore it; need custom domain (or user site) for working robots.txt. Sitemap can live in subpath but robots.txt Sitemap line then unavailable.
