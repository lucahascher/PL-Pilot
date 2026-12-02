# PL/Pilot website

The project page for PL/Pilot: one page, built with SvelteKit and Tailwind CSS and prerendered to plain HTML.
It ships **no JavaScript** (`csr = false` in `src/routes/+layout.ts`), so it can be served with a strict
Content-Security-Policy (`default-src 'none'`), and it loads nothing from third parties (no web fonts, no analytics).

| Path | What |
|---|---|
| `src/routes/+page.svelte` | the page: all texts and sections |
| `src/lib/components/` | header, footer, icons (the plug-in's own icon set), screenshot frame |
| `src/lib/assets/screenshots/` | copies of `docs/images/*.png` (rendered by the harness with `--screenshots`) |
| `src/lib/site.ts` | links (repository, download of the latest release) |
| `Dockerfile`, `nginx.conf` | the image: unprivileged nginx on port 8080, `/healthz` for the probes |

## Develop

Node.js 22.17+ is needed (SvelteKit 3):

```sh
npm install
npm run dev      # http://localhost:5173
npm run check    # svelte-check / TypeScript
npm run build    # -> build/
```

Without a local Node.js, use a container:

```sh
docker build -t plpilot-site .
docker run --rm -p 8090:8080 plpilot-site     # http://localhost:8090
```

When the screenshots in `docs/images` change, copy them to `src/lib/assets/screenshots`.

## Deploy

Pushing a change under `website/` to `main` runs `.github/workflows/website.yml`: it builds
`ghcr.io/lucahascher/plpilot-site:<commit>`, rolls it out on the VPS (namespace `plpilot`, manifests in
`kubeConfigVPS/plpilot_site`) and records the tag in `kubeConfigVPS/overlays/vps`. The repository variable
`SITE_URL` (e.g. `https://plpilot.example`) becomes the canonical URL of the page and is used for the health check.
