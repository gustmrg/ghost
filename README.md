<p align="center">
  <img src="src/Ghost/wwwroot/favicon.svg" alt="Ghost" width="96" />
</p>

<h1 align="center">Ghost</h1>

<p align="center">
  Ephemeral, anonymous one-to-one chat. No accounts, nothing saved on the server.
</p>

---

## How it works

1. Someone opens Ghost and starts a chat. They get an invite link (`/#<token>`) to send to one person.
2. The second person opens the link and joins. From then on the link is spent: nobody else can join.
3. Both get a random nickname and talk in real time over SignalR.
4. The conversation exists only while someone is in it. If a participant disconnects (closed tab, lost network), they have **10 minutes** to come back. When both have left, or their 10 minutes run out, the conversation is deleted.

What lives where:

| Where | What | How long |
| ----- | ---- | -------- |
| Server memory | Who is in each conversation and, for a participant who is away, the messages they missed | Until both participants are gone |
| Browser `sessionStorage` | The conversation history and the participant secret | Until the tab is closed |

The invite token sits in the URL fragment, so it never reaches the server in an HTTP request or ends up in proxy logs. A server restart (including each deploy) ends every active conversation.

## Stack

| Part | Technology |
| ---- | ---------- |
| Server | .NET 11, ASP.NET Core (slim builder), SignalR, Native AOT |
| Client | Plain HTML, CSS and JavaScript served from `wwwroot`, with the vendored SignalR browser client |
| State | In memory, single instance |
| Image | `runtime-deps` chiseled (no shell, non-root), about 32 MB, about 15 MB of RAM at idle |
| Deploy | GitHub Actions → GHCR → SSH forced command on the VPS → Docker Compose behind nginx |

## Repository layout

```text
src/Ghost/            # the whole app: server + wwwroot
  Chat/               # hub, in-memory registry, sweeper, rate limits
  wwwroot/            # index.html, app.js, app.css, lib/signalr.min.js
deploy/               # files that live on the VPS (compose, deploy script, nginx site)
.github/workflows/    # build and deploy pipeline
```

## Running locally

Requires the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```bash
cd src/Ghost
dotnet run
```

Open `http://localhost:5080`, start a chat, and open the invite link in another browser window (a different tab works too, as long as it is not a duplicated tab).

To try the production image:

```bash
docker build -t ghost:local src/Ghost
GHOST_IMAGE=ghost GHOST_TAG=local docker compose -f deploy/compose.yml up -d --wait
```

## Deploy

Every push to `main` that touches `src/Ghost/**` builds `ghcr.io/gustmrg/ghost:<sha>` and deploys it:

- The deploy job runs in the `production` environment, joins the tailnet as `tag:ci`, and opens SSH as `deploy` on port 2222 of the VPS. Port 22 is closed to the internet.
- That key is restricted in `authorized_keys` to a forced command (`deploy/deploy.sh`, installed as `/usr/local/bin/ghost-deploy`) that accepts only a commit SHA.
- The script pulls the image, waits for the container healthcheck, and rolls back to the previous SHA if it fails.

Actions are pinned by commit SHA, and Dependabot keeps them and the base images up to date.

The files in `deploy/` are copied to the VPS by hand. They change rarely, and the CI key cannot write files.

## Updating the SignalR client

`wwwroot/lib/signalr.min.js` is `@microsoft/signalr` 11.0.0 (`dist/browser/signalr.min.js`), copied as-is from the npm package.

## License

MIT. See [LICENSE](LICENSE).
