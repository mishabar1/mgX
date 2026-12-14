# Deploy: one Droplet, Docker Compose

Runs mgX on a single DigitalOcean Droplet.

| Piece | What it does |
|---|---|
| `.github/workflows/docker-image.yml` | On every push to `main`, builds the `Dockerfile` and publishes `ghcr.io/mishabar1/mgx:latest` (GitHub Container Registry, public). |
| `docker-compose.yml` | Two containers: `mgx` (the app) and `caddy`. |
| `Caddyfile` | Caddy terminates HTTPS for `mg.mishabar.com` (it gets and renews the certificate by itself), compresses responses and proxies to `mgx:8080`, WebSockets included. While a deploy swaps the app container it keeps a request waiting (up to 30 s) instead of answering 502. It also answers `tutter.mishabar.com` (TUTTER, its own repo and container on this Droplet, on the `mgx_default` network) and proxies to `tutter:8000`. |
| `cloud-init.yml` | First boot of the Droplet: installs Docker, downloads the two files above into `/opt/mgx`, starts them, and adds the update job. |

## Data

SQLite lives at `/data/mgx.db` inside the `mgx` container, on the `mgx-data` Docker volume, so users and
games survive deploys and restarts.

## How a deploy reaches the Droplet

Nothing pushes to the Droplet. A cron job on it (`/etc/cron.d/mgx`) runs every minute:
`docker compose pull` then `docker compose up -d`. When the registry has a new image, the `mgx`
container is replaced; otherwise nothing happens.

## Creating the Droplet

Ubuntu LTS image, paste `cloud-init.yml` as User data, then point the `mg.mishabar.com` DNS record
(type A) at the Droplet's address.

## Changing `docker-compose.yml` or `Caddyfile`

The Droplet does not re-download these two files. After changing them, copy the new version to
`/opt/mgx` on the Droplet and run `docker compose up -d` there. Caddy reads `Caddyfile` only when
it starts, so after changing that file also run `docker compose restart caddy`.


## The AI players' language model

AI players ask a language model through OpenRouter when the container has `OPENROUTER_API_KEY`
(`docker-compose.yml` passes it on from the host). The key lives only in `/opt/mgx/.env` on the
Droplet, one line: `OPENROUTER_API_KEY=...` (`chmod 600`). After changing it:
`cd /opt/mgx && docker compose up -d`. Without the key the AI players use their built-in rules.
The server log says which at start (`[llm] on, model ...` / `[llm] off`) and logs every call.