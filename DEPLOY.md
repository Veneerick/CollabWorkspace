# Deploying CollabWorkspace

This puts the whole app online at your own domain, with HTTPS, saved data, and the Run button working.

## What you're deploying

One small Linux server runs everything with Docker Compose:

| Piece | Job |
|---|---|
| **Caddy** | Serves your domain over HTTPS and passes traffic to the app |
| **app** | The Blazor site you built |
| **Judge0** (+ worker, Postgres, Redis) | Runs the code people press Run on, in isolation |
| **Supabase** (outside the server) | Stores workspaces, files and chat so restarts don't lose them |

Run it on a **virtual server (VPS)**, not a typical app-hosting platform. Judge0 needs a privileged container and kernel settings that Render, Railway, Fly.io and similar services don't allow. If you don't need Run, see "Hosting without Run" at the end.

## What you need

- A domain name you can edit DNS for.
- A VPS with **2 vCPU and 2 GB RAM or more** (4 GB is better if several people run code). Any provider works: Hetzner, DigitalOcean, Linode, Vultr, AWS Lightsail.
- **Ubuntu 22.04 LTS** on the server. It's the safest choice for Judge0 (see step 2).
- A free Supabase project.

## 1. Point your domain at the server

Create an **A record** for your domain (for example `collab.example.com`) pointing to the server's public IP address. Wait a few minutes. `ping collab.example.com` should show that IP.

## 2. Prepare the server

Connect with SSH, then install Docker and open the firewall:

```bash
curl -fsSL https://get.docker.com | sudo sh
sudo ufw allow 22 && sudo ufw allow 80 && sudo ufw allow 443 && sudo ufw --force enable
```

**Judge0 needs the older "cgroup v1" mode.** Check what the server uses:

```bash
stat -fc %T /sys/fs/cgroup
```

- It prints `tmpfs`: you're on cgroup v1. Skip to step 3.
- It prints `cgroup2fs`: switch to v1.

```bash
sudo nano /etc/default/grub
# find the line starting with GRUB_CMDLINE_LINUX= and add inside the quotes:
#   systemd.unified_cgroup_hierarchy=0
sudo update-grub
sudo reboot
```

After the reboot, run the check again. It should now say `tmpfs`. If the provider uses its own boot setup and ignores GRUB, or you'd rather not change this, set `RUN_CODE=false` in step 4 and the editor still works, just without Run.

## 3. Set up Supabase

1. Create a project at supabase.com and note the **database password** you choose.
2. Click **Connect** and copy the **Session pooler** connection details. The username looks like `postgres.<project-ref>`.
3. Build the connection string in this form:

```
Host=aws-0-REGION.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.PROJECTREF;Password=YOUR_DB_PASSWORD;SSL Mode=Require;Trust Server Certificate=true
```

The app creates its two tables (`workspaces`, `files`) on first start, so there's nothing to set up by hand.

## 4. Copy the project and configure it

Copy the project folder to the server (for example `scp -r CollabWorkspace user@your-server:~/`, or use git), then:

```bash
cd ~/CollabWorkspace
cp .env.example .env
nano .env
```

Fill in:

- `DOMAIN`: your domain.
- `SUPABASE_CONNECTION`: the string from step 3, keeping the quotes.
- `RUN_CODE`: `true`, or `false` if you skipped Judge0.
- `JUDGE0_SECRET`, `JUDGE0_DB_PASSWORD`, `JUDGE0_REDIS_PASSWORD`: three different long random values. Generate each with `openssl rand -hex 24`.

## 5. Start it

```bash
docker compose up -d --build
```

The first build takes a few minutes. Then check:

```bash
docker compose ps                  # all services should be "running"
docker compose logs -f app         # look for "Loaded N workspace(s) from the database."
```

Open `https://your-domain`. Caddy gets the HTTPS certificate on first visit, which can take up to a minute. `https://your-domain/healthz` should show `ok`.

## 6. Check that it all works

1. Open the site in two different browsers, create a workspace in one, and join it from the other with the invite link. Type in both and watch the text sync.
2. Open `Program.cs` and press **Run** (or Ctrl+Enter). You should see `Hello, world`.
3. Restart the app and confirm the workspace is still there:

```bash
docker compose restart app
```

## Day-to-day

| Task | Command |
|---|---|
| See logs | `docker compose logs -f app` |
| Update after changing code | copy the new files up, then `docker compose up -d --build` |
| Restart | `docker compose restart app` |
| Stop everything | `docker compose down` |

Restarting disconnects people for a few seconds, and their browsers reconnect on their own. Changes are saved a couple of seconds after typing stops, so a crash can lose only the last moments of typing.

## Security: read this before sharing the link

- **Anyone who has a workspace code can edit it and run code.** There are no accounts. Treat codes like passwords, and don't post them publicly. The home page no longer lists other people's workspaces.
- **Judge0 stays private.** Never add a `ports:` entry to the `judge0` service, and keep ports 80 and 443 as the only ones open. Submitted code has no network access and has time and memory limits.
- **Your secrets live in `.env`.** Don't commit it (it's already in `.gitignore`).
- **Limits built into the app:** 500 workspaces, 50 files per workspace, 500,000 characters per file, 500 characters per chat message.
- **Before opening to the public**, add logins. That's the biggest missing piece for a team product, and a good next step.

## Troubleshooting

| Symptom | Likely cause and fix |
|---|---|
| Browser says the site can't be reached | DNS not pointing at the server yet, or ports 80 and 443 are blocked at the provider's firewall |
| Certificate error right after starting | Wait a minute and reload. Check `docker compose logs caddy` for DNS errors |
| "Can't reach the code runner" | Judge0 isn't up. Run `docker compose logs judge0 judge0-worker`. Wait a minute after start. Confirm cgroup v1 (step 2) |
| Run shows "Internal Error" or never finishes | Almost always cgroup v2. Redo step 2 |
| App exits at start with a database error | Wrong `SUPABASE_CONNECTION`. Check the `postgres.<ref>` username, password, and that you used the Session pooler |
| Supabase connection times out | The direct connection is IPv6 only. Use the Session pooler string instead |
| "Connection lost. Reconnecting..." banner | Network hiccup or app restart. It clears by itself; use Reload if it fails |
| Workspaces vanish after restart | `SUPABASE_CONNECTION` is empty, so data is only in memory |

## Hosting without Run

If you only want the editor, chat and file sync, you can use a normal app host such as Render, Railway, Fly.io or Azure App Service:

- Deploy using the included `Dockerfile` (listens on port 8080).
- Set the environment variables `Judge0__Enabled=false` and `ConnectionStrings__Supabase=...`.
- **Run exactly one instance.** Live edits are kept in memory, so two instances would each hold different copies.
- Make sure WebSockets are enabled (Azure needs this switched on).

## Running it on your own computer instead

For local testing, `dotnet run` is enough. To also try Run locally, start Judge0 with `docker compose -f docker-compose.judge0.yml up -d` (see its notes about cgroup v1).
