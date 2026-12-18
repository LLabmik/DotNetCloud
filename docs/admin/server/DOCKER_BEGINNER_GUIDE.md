# DotNetCloud — Docker Deployment Guide (Beginner-Friendly)

> **Last Updated:** 2026-12-18
> **Audience:** Self-hosters who are new to Docker
> **Time to complete:** ~20 minutes

> **Already running DotNetCloud in Docker and losing data when it restarts?** Read
> [How Docker Stores Data (and Why Data Disappears)](#how-docker-stores-data-and-why-data-disappears)
> first, then check that your compose file has the `volumes:` section shown in
> [Deploy DotNetCloud](#deploy-dotnetcloud).

---

## Table of Contents

1. [What Is Docker?](#what-is-docker)
2. [Before You Start](#before-you-start)
3. [Install Docker](#install-docker)
4. [How Docker Stores Data (and Why Data Disappears)](#how-docker-stores-data-and-why-data-disappears)
5. [Deploy DotNetCloud](#deploy-dotnetcloud)
6. [First Start: Create Your Admin Account](#first-start-create-your-admin-account)
7. [Verify Your Data Survives a Restart](#verify-your-data-survives-a-restart)
8. [Everyday Commands](#everyday-commands)
9. [Understanding Your Data](#understanding-your-data)
10. [Backing Up and Restoring](#backing-up-and-restoring)
11. [Updating DotNetCloud](#updating-dotnetcloud)
12. [Adding HTTPS](#adding-https)
13. [Troubleshooting](#troubleshooting)
14. [Next Steps](#next-steps)

---

## What Is Docker?

Docker runs applications inside isolated "containers." Think of a container as a lightweight, self-contained package that includes DotNetCloud, its database, and everything they need to run — without installing any of that directly on your machine.

A good way to picture the pieces:

- An **image** is the recipe (or an installer disc). It is read-only and never changes once built.
- A **container** is a running instance of an image. It is a process, not a small virtual machine.
- A **volume** is a separate storage area that Docker plugs into a container. It is where your data must live if you want to keep it.
- **Docker Compose** reads one file (`docker-compose.yml`) and starts all the containers from it together — in DotNetCloud's case, the server and the PostgreSQL database.

> **The most important thing to understand before you start:** anything written _inside_ a container is temporary. It disappears when that container is deleted or recreated — for example by `docker compose down`, an update, or `docker rm`. Only data stored in a **volume** (or a host bind mount) survives. The rest of this guide shows exactly which volumes DotNetCloud needs.

**Why use Docker for DotNetCloud?**

- **No manual setup.** You don't install .NET, PostgreSQL, or configure services yourself. Docker handles all of it.
- **Easy cleanup.** If you want to remove DotNetCloud, just delete the containers. Your system stays clean.
- **Easy updates.** Pull a new image, recreate the container, done.
- **Same on every machine.** Works identically on Linux, Windows, or macOS.

**Key terms** you'll see in this guide:

| Term                | What It Means                                                                                         | Survives container removal?            |
| ------------------- | ----------------------------------------------------------------------------------------------------- | -------------------------------------- |
| **Image**           | A read-only blueprint for running software (like an installer disc)                                   | Yes (stored by Docker)                 |
| **Container**       | A running instance of an image (like a running program)                                               | No — recreated from the image          |
| **Named volume**    | A storage area managed by Docker and attached to a container                                          | **Yes**                                |
| **Bind mount**      | A folder on your host machine attached to a container                                                 | **Yes** (as long as the folder exists) |
| **Docker Compose**  | A tool that starts multiple containers together from one config file                                  | —                                      |
| **Compose project** | The set of containers and volumes created from one compose file; its name defaults to the folder name | —                                      |

---

## Before You Start

A few quick checks make the first deployment much smoother:

- **Computer:** 2 CPU cores and at least 4 GB of RAM (8 GB recommended). Disk space depends on how much you will store — uploaded files live in Docker volumes, so leave room for them plus the database.
- **Port 8080 must be free** on the machine (it is where the web interface listens). If something else already uses 8080, see [Troubleshooting](#troubleshooting).
- **Internet access** for the first start — Docker downloads the DotNetCloud and PostgreSQL images (several hundred MB the first time).
- **A terminal** where you can type the commands:
  - Windows: **PowerShell** (press Start, type `PowerShell`)
  - Linux/macOS: your normal terminal
- **A place for your data.** This guide uses **named volumes** (Docker-managed), which need no host folder paths and avoid permission problems. If you prefer to keep data in a folder you can see (a bind mount), see [Named volumes vs bind mounts](#named-volumes-vs-bind-mounts).
- **Docker must be running** before any `docker` command works. On Windows/macOS open Docker Desktop and wait until it says the engine is running; on Linux run `sudo systemctl start docker`.

**Terminal tips**

- Type commands exactly as shown. Linux and macOS commands are case-sensitive.
- A line starting with `#` is a comment, not a command.
- If a command seems to do nothing, wait — downloading images or starting the database can take a minute.
- Run all `docker compose` commands **from the same folder** as your `docker-compose.yml`. This matters for finding the right volumes (more on that below).

---

## Install Docker

### Linux (Ubuntu, Debian, Mint)

```bash
# Install Docker
sudo apt update
sudo apt install -y docker.io docker-compose-plugin

# Let your user run Docker without sudo
sudo usermod -aG docker $USER
```

**Important:** Log out and log back in (or reboot) for the group change to take effect. If you skip this you will see `permission denied while trying to connect to the Docker daemon socket` on every `docker` command.

Verify it works:

```bash
docker --version
docker compose version
docker run --rm hello-world
```

You should see version numbers for both, then a `Hello from Docker!` message. If `docker compose version` fails, your Docker is too old — see the [Docker official install guide](https://docs.docker.com/engine/install/) for updated packages.

### Windows

1. Download **Docker Desktop** from [docker.com/products/docker-desktop](https://www.docker.com/products/docker-desktop)
2. Run the installer and follow the prompts
3. When asked, choose **WSL 2 backend** (recommended)
4. Restart your computer when prompted
5. Start **Docker Desktop** from the Start menu and wait until it reports the engine is running (the whale icon in the notification area stops animating)
6. Open PowerShell and verify:

```powershell
docker --version
docker compose version
docker run --rm hello-world
```

> **Note:** Docker Desktop on Windows requires Windows 10/11 Pro, Enterprise, or Education with WSL 2. Windows Home works too with WSL 2 enabled. You need at least 4 GB of RAM (8 GB recommended).

### macOS

1. Download **Docker Desktop** from [docker.com/products/docker-desktop](https://www.docker.com/products/docker-desktop)
2. Choose **Mac with Intel chip** or **Mac with Apple chip** as appropriate
3. Open the `.dmg` file and drag Docker to Applications
4. Launch Docker Desktop from Applications and wait until it says the engine is running
5. Verify in a terminal:

```bash
docker --version
docker compose version
docker run --rm hello-world
```

> **If `docker run --rm hello-world` says "Cannot connect to the Docker daemon":** Docker isn't running. Start Docker Desktop (Windows/macOS) or run `sudo systemctl start docker` (Linux).

---

## How Docker Stores Data (and Why Data Disappears)

This section is the difference between a deployment that keeps your files forever and one that loses everything the first time the container is recreated.

### The one rule: containers are disposable, volumes are permanent

When Docker creates a container it adds a thin writable layer on top of the image. Anything the application writes there — including an uploaded file, a database, a certificate or an encryption key — lives only as long as that container exists. When the container is removed and recreated, the writable layer is thrown away.

Docker **volumes** are separate storage areas, kept outside the container. They are attached to the container at a specific path (for example `/app/data`) and keep their contents across container removal and recreation, image updates, and host reboots.

Because a plain `docker compose restart` keeps the _same_ container, it can make a broken setup look fine — the writable layer is still there. The loss only shows up when the container is recreated. That is why the [verification test](#verify-your-data-survives-a-restart) below uses `docker compose down` followed by `docker compose up -d`, not `restart`.

| What you run                                      | What Docker does                               | Named/bind volumes kept?               | Files written inside the container kept? |
| ------------------------------------------------- | ---------------------------------------------- | -------------------------------------- | ---------------------------------------- |
| `docker compose restart`                          | Stops and starts the **same** container        | Yes                                    | Yes (same container)                     |
| `docker compose stop` / `docker compose start`    | Stops and starts the **same** container        | Yes                                    | Yes (same container)                     |
| `docker compose down` then `docker compose up -d` | **Removes** the container, creates a new one   | Yes                                    | **No**                                   |
| `docker compose pull` then `docker compose up -d` | **Recreates** the container with the new image | Yes                                    | **No**                                   |
| `docker rm` then `docker run`                     | **Removes** and creates a new container        | Yes — if you pass the same `-v` volume | **No**                                   |
| `docker compose down -v`                          | Removes containers **and volumes**             | **No**                                 | **No**                                   |

### What DotNetCloud must persist

| Container     | Path inside container      | Volume             | What it holds                                                                                                                                                                                                                                 | If lost                                                                             |
| ------------- | -------------------------- | ------------------ | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------- |
| `dotnetcloud` | `/app/data`                | `dotnetcloud-data` | Uploaded file content (`storage/`), upload scratch space (`tmp/`), session/login keys (`data-protection-keys/`), OAuth/OpenID keys (`oidc-keys/`), the self-signed internal TLS certificate (`certs/`), and the default-user-content template | All files disappear; everyone is logged out; tokens become invalid; template resets |
| `db`          | `/var/lib/postgresql/data` | `dotnetcloud-db`   | The PostgreSQL database — users, organizations, settings, file metadata, chats, calendars, notes, contacts, etc.                                                                                                                              | All accounts, settings and metadata disappear                                       |
| `dotnetcloud` | `/app/logs`                | `dotnetcloud-logs` | Server log files (optional to keep)                                                                                                                                                                                                           | Logs disappear (not user data)                                                      |

> **You need both `dotnetcloud-data` and `dotnetcloud-db`.** They are two halves of the same data: the database records what each file is, and `/app/data` holds the actual file bytes and encryption keys. Backing up or restoring only one leaves an inconsistent instance.

The image sets `DOTNETCLOUD_DATA_DIR=/app/data` for you. The volume must be mounted **exactly at `/app/data`**. If you mount it somewhere else (for example `/data`), the server writes to `/app/data` inside the container's temporary layer instead — and that data is lost on recreation.

The server automatically stores file content under `${DOTNETCLOUD_DATA_DIR}/storage` (so `/app/data/storage` in Docker). You do **not** need to set `Files__StoragePath` — and if you do set it to another path, you must mount a volume at that path too.

### Why people lose data: the usual mistakes

1. **No `volumes:` section in the compose file** (or a `docker run` without `-v`). Everything is written to the container's temporary layer and disappears when the container is recreated.
2. **Mounting the wrong container path.** Mounting `/data` or `/var/lib/dotnetcloud` instead of `/app/data` means the app never uses the volume.
3. **Running from a different folder or renaming the project.** Compose normally names volumes `<project>_<volume>`, where `<project>` defaults to the folder name. Run from another folder and Docker creates a new, empty set of volumes — your old data is still on disk, just not attached. The compose file in this guide sets explicit volume `name:` values to avoid this, and you can check what exists with `docker volume ls`.
4. **Deleting volumes on purpose.** `docker compose down -v`, `docker volume rm`, `docker volume prune`, and `docker system prune --volumes` all delete data. Plain `docker compose down`, `docker system prune` (without `--volumes`), and `docker image prune` do not delete volumes.
5. **Removing or renaming the volume names** in the compose file after first start. Compose then attaches fresh empty volumes under the new names.
6. **Linux ownership problems with bind mounts.** If you mount a host folder the container cannot write to, uploads fail. See [Named volumes vs bind mounts](#named-volumes-vs-bind-mounts).

### Named volumes vs bind mounts

There are two ways to persist data. For a first deployment, **named volumes are recommended**.

|                   | Named volume (recommended)                                 | Bind mount (host folder)                           |
| ----------------- | ---------------------------------------------------------- | -------------------------------------------------- |
| Example           | `dotnetcloud-data:/app/data`                               | `./data:/app/data`                                 |
| Managed by        | Docker                                                     | You                                                |
| Permissions       | Handled by Docker — usually no setup                       | You must fix ownership on Linux                    |
| Where the data is | Docker's storage area (`docker volume inspect` to find it) | A folder you choose, easy to see and copy          |
| Best for          | Most users, beginners                                      | Users who want to inspect/edit/mount data directly |

To use a bind mount instead, create the folders first and replace the named volumes in the `dotnetcloud` service:

```yaml
volumes:
  - ./data:/app/data
  - ./logs:/app/logs
```

and in the `db` service:

```yaml
volumes:
  - ./db-data:/var/lib/postgresql/data
```

On Linux, the DotNetCloud container runs as user ID **1654**, so give it ownership of those folders (and make sure the folders exist first):

```bash
mkdir -p data logs db-data
sudo chown -R 1654:1654 data logs
```

On Windows and macOS with Docker Desktop, file-sharing handles ownership automatically. On Fedora/RHEL with SELinux, append `:Z` to the mount (for example `./data:/app/data:Z`).

> **Do not mix the two for the same data.** If you switch from named volumes to bind mounts after first start, the new folders are empty — that is not lost data, it is a new location. Copy the old data in (or keep using the volume) first.

### Check what your containers are really using

After starting (or before recreating) you can confirm the mounts:

```bash
# See the rows and status for both containers
docker compose ps

# List the volumes Docker knows about
docker volume ls

# Show every mount for the app container
docker inspect dotnetcloud

# Same thing as a short table (Linux/macOS)
docker inspect dotnetcloud --format '{{range .Mounts}}{{.Type}} {{.Source}} -> {{.Destination}}{{println}}{{end}}'
```

In the `docker inspect` output, look for the `"Mounts"` section — you want lines whose `"Destination"` is `/app/data` and `/app/logs`, pointing at the `dotnetcloud-data` and `dotnetcloud-logs` volumes. For the database container, the destination must be `/var/lib/postgresql/data` and the source must be `dotnetcloud-db`.

You can also ask Compose to print the fully expanded configuration (including volume names):

```bash
docker compose config
```

### Never lose data: quick checklist

- `volumes:` exists in the compose file and `dotnetcloud-data` is mounted at `/app/data`.
- `dotnetcloud-db` is mounted at `/var/lib/postgresql/data` in the `db` service.
- `docker inspect` shows both mounts.
- You never run `docker compose down -v` (or `docker volume prune`, or `docker system prune --volumes`) unless you truly want to erase everything.
- You take a backup before every update.
- You run the [persistence test](#verify-your-data-survives-a-restart) after your first start.

---

## Deploy DotNetCloud

### Step 1: Create a Project Folder

Pick a location to store your compose file. This guide uses `~/dotnetcloud` on Linux/macOS and `$HOME\dotnetcloud` on Windows.

```bash
mkdir ~/dotnetcloud && cd ~/dotnetcloud
```

On Windows (PowerShell):

```powershell
mkdir $HOME\dotnetcloud; cd $HOME\dotnetcloud
```

Run every `docker compose` command in this guide from this folder. If you move or rename the folder later, the compose file's explicit volume names keep the same volumes attached (that's what the `name:` entries at the bottom of the file are for).

### Step 2: Create the Compose File

Create a file called `docker-compose.yml` in that folder with this content:

```yaml
services:
  # --- DotNetCloud Server ---
  dotnetcloud:
    image: dotnetcloud/server:latest
    container_name: dotnetcloud
    restart: unless-stopped
    ports:
      - "8080:8080" # Access DotNetCloud at http://localhost:8080
    environment:
      ASPNETCORE_ENVIRONMENT: Production
      # All application state goes under this directory; keep the volume mount below in sync.
      DOTNETCLOUD_DATA_DIR: /app/data
      # The image's appsettings default is SqlServer; tell it we are using PostgreSQL.
      Database__Provider: postgresql
      ConnectionStrings__DefaultConnection: "Host=db;Port=5432;Database=dotnetcloud;Username=dotnetcloud;Password=CHANGE_ME_db_password"
      Serilog__FilePath: /app/logs/dotnetcloud-.log
      # First-start admin account. Remove these three lines after your first login.
      DotNetCloud__AdminUsername: admin
      DotNetCloud__AdminEmail: admin@example.com
      DotNetCloud__AdminPassword: "CHANGE_ME_Str0ng!Password"
    volumes:
      - dotnetcloud-data:/app/data # Files, keys, certs and template — MUST be preserved
      - dotnetcloud-logs:/app/logs # Log files (optional)
    depends_on:
      db:
        condition: service_healthy # Wait for database to be ready

  # --- PostgreSQL Database ---
  db:
    image: postgres:16-alpine
    container_name: dotnetcloud-db
    restart: unless-stopped
    environment:
      POSTGRES_USER: dotnetcloud
      POSTGRES_PASSWORD: "CHANGE_ME_db_password" # ⚠️ Must match the connection string above
      POSTGRES_DB: dotnetcloud
    volumes:
      - dotnetcloud-db:/var/lib/postgresql/data # Database files — MUST be preserved
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U dotnetcloud -d dotnetcloud"]
      interval: 10s
      timeout: 5s
      retries: 5

volumes:
  # Explicit names keep the same volumes no matter which folder you run Compose from.
  dotnetcloud-data:
    name: dotnetcloud-data
  dotnetcloud-db:
    name: dotnetcloud-db
  dotnetcloud-logs:
    name: dotnetcloud-logs
```

> **⚠️ Change the passwords!**
>
> - Replace **both** `CHANGE_ME_db_password` values (the connection string and `POSTGRES_PASSWORD`) with the same strong password. They must match or DotNetCloud cannot connect to the database.
> - Replace `CHANGE_ME_Str0ng!Password` with your own admin password. It must be at least 8 characters and include uppercase, lowercase, a digit, and a symbol.

**What the important lines do**

- `volumes:` (at the bottom) defines the three named volumes; the `name:` entries make the actual Docker volume names fixed (`dotnetcloud-data`, `dotnetcloud-db`, `dotnetcloud-logs`) instead of depending on the folder name. This is what protects your data if you move the folder.
- `- dotnetcloud-data:/app/data` attaches the persistent data volume where the server expects it. **Never remove this line.**
- `- dotnetcloud-db:/var/lib/postgresql/data` does the same for PostgreSQL. **Never remove this line.**
- `Database__Provider: postgresql` tells DotNetCloud to use PostgreSQL (the built-in default is SQL Server).
- `DotNetCloud__AdminUsername`, `DotNetCloud__AdminEmail` and `DotNetCloud__AdminPassword` create your first admin account on first start. They are only needed until that account exists.
- `depends_on: db: condition: service_healthy` makes the server wait until PostgreSQL is accepting connections.
- `restart: unless-stopped` makes Docker restart a container automatically after a crash or machine reboot.

> **Already used an older version of this guide?** Earlier examples did not set `name:` on the volumes, so Compose named them after your folder (for example `dotnetcloud_dotnetcloud-data` and `dotnetcloud_dotnetcloud-db`). Before switching to the file above, run `docker volume ls` and look for your existing volumes. Either set `name:` to your existing volume names (safest), or migrate/copy the old volume contents to the new names first — starting with a different name makes Compose create empty volumes.

> **Using a source checkout instead of the published image?** Replace `image: dotnetcloud/server:latest` with:
>
> ```yaml
> build:
>   context: .
>   dockerfile: Dockerfile
> ```
>
> and run the commands from the repository root. See the [Docker Setup Guide](../../development/DOCKER_SETUP.md) for developer details.

### Step 3: Start DotNetCloud

From the folder containing `docker-compose.yml`:

```bash
docker compose up -d
```

What this does:

- Downloads the DotNetCloud and PostgreSQL images (first time only, may take a few minutes)
- Creates the three volumes if they do not already exist (**this is where your data will live**)
- Creates and starts both containers
- The `-d` flag runs them in the background

You can watch the startup progress:

```bash
docker compose logs -f dotnetcloud
```

Press `Ctrl+C` to stop watching logs (the containers keep running).

Wait until you see a line like `Now listening on: http://[::]:8080` in the DotNetCloud logs — that means it is ready. You can also check the container status:

```bash
docker compose ps
```

Both containers should show `Up`; the app becomes `(healthy)` after its first health check (up to ~30 seconds). If a container says `Restarting` or `Exited`, see [Troubleshooting](#troubleshooting).

> **Don't rush off.** Continue with the next two sections: first-start admin setup and the persistence test.

---

## First Start: Create Your Admin Account

On first start DotNetCloud creates its database tables and, while the database has no users, creates an administrator from the three `DotNetCloud__Admin*` environment variables in your compose file. There is no separate setup-wizard command to run inside the container.

1. Make sure the compose file contains:
   - `DotNetCloud__AdminUsername` (for example `admin`)
   - `DotNetCloud__AdminEmail` (optional, but recommended; used for account recovery)
   - `DotNetCloud__AdminPassword` (must be 8+ characters with uppercase, lowercase, digit, and symbol)
2. Wait for the app container to become healthy: `docker compose ps`.
3. If you started the container before adding those variables, add them and run `docker compose up -d` — the container is recreated with the new environment while the volumes are kept, and the admin is created because the database still has zero users.

**After your first successful login, remove the admin variables:**

Edit `docker-compose.yml` and delete the three `DotNetCloud__Admin*` lines (especially the password). Then apply the change:

```bash
docker compose up -d
```

Compose recreates the container because the environment changed, and **your data stays** because it lives in the volumes. The admin seeding is only used while there are no users, so removing these settings afterwards does not lock you out.

> **Forgotten admin credentials with zero users?** Add the variables again and run `docker compose up -d`. If users already exist, the seeder does nothing — use another admin account or restore a backup.

---

## Open DotNetCloud

Open your browser and go to:

```
http://localhost:8080
```

Log in with the admin username and password from your compose file.

If you're accessing DotNetCloud from another device on your network, use your server's IP or hostname instead of `localhost`:

```
http://192.168.1.100:8080
```

You can also check the server's health from a terminal:

```bash
curl http://localhost:8080/health/live
```

It should return `Healthy`.

---

## Verify Your Data Survives a Restart

Do this once after deployment. It proves your volumes are attached correctly _before_ you trust them with real data.

1. Log in, upload a small test file (or create a folder/note), and remember its name.
2. Recreate both containers **without deleting volumes**:

   ```bash
   docker compose down
   docker compose up -d
   ```

3. Wait until `docker compose ps` shows the app as healthy again, then log in.
4. Confirm your test file is still there.
5. Confirm the volumes exist and are attached:

   ```bash
   docker volume ls
   docker inspect dotnetcloud
   docker inspect dotnetcloud-db
   ```

   You should see `dotnetcloud-data`, `dotnetcloud-db` and `dotnetcloud-logs` in the volume list. The app container's `"Mounts"` section should map `dotnetcloud-data` to `/app/data` and `dotnetcloud-logs` to `/app/logs`; the database container's mounts should map `dotnetcloud-db` to `/var/lib/postgresql/data`.

If the test file is missing, or if you see new `something_dotnetcloud-data` volumes appear, check:

- Was the volume mounted at `/app/data` (not `/data`)?
- Did you use `docker compose down -v` by mistake?
- Did you change the volume names / folder / compose project name?
- Does `docker inspect` show the mounts you expect?

> **`docker compose restart` does not test this.** It keeps the same container and its temporary layer. Always use `down` then `up -d`.

---

## Everyday Commands

Run all of these from the folder where your `docker-compose.yml` lives.

### Check Status

```bash
# Are the containers running and healthy?
docker compose ps

# Check the app's health endpoint
curl http://localhost:8080/health/live
```

In `docker compose ps`, `Up ... (healthy)` means the server is responding. `starting` is normal for the first ~30 seconds after a start.

### View Logs

```bash
# See recent logs from all containers
docker compose logs --tail=50

# Follow DotNetCloud logs in real-time
docker compose logs -f dotnetcloud

# Follow database logs
docker compose logs -f db
```

Press `Ctrl+C` to stop following logs — the containers keep running.

### Restart, Stop and Start

```bash
# Restart both containers (keeps the same containers and data)
docker compose restart

# Restart only DotNetCloud (not the database)
docker compose restart dotnetcloud

# Stop all containers (keeps containers and data)
docker compose stop

# Start them again
docker compose start
```

> **`restart` vs `up -d`:** `docker compose restart` keeps the existing containers, so it does **not** pick up changes to `docker-compose.yml` (for example new environment variables). After editing the compose file, run `docker compose up -d` — Compose recreates only the containers whose configuration changed, and your volumes stay attached.

### Full Shutdown (Remove Containers)

```bash
# Remove containers but KEEP all data volumes
docker compose down

# Start again
docker compose up -d
```

> **⚠️ Never use `docker compose down -v`** unless you want to **permanently delete all your data** (files, database, everything). The `-v` flag removes volumes. The same goes for `docker volume prune`, `docker volume rm`, and `docker system prune --volumes`.

### Look Inside a Container

```bash
# Open a shell in the server container
docker exec -it dotnetcloud sh

# Open a PostgreSQL prompt
docker exec -it dotnetcloud-db psql -U dotnetcloud -d dotnetcloud
```

Type `exit` to leave the shell/prompt.

---

## Understanding Your Data

All your data lives in Docker **volumes** — persistent storage that survives container restarts, container removal, updates, and reboots.

| Volume             | Used by       | Mounted at                 | Contains                                                                                                                                                                                                                                                     | What happens if deleted                                                                  |
| ------------------ | ------------- | -------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ---------------------------------------------------------------------------------------- |
| `dotnetcloud-data` | `dotnetcloud` | `/app/data`                | Uploaded file content (`storage/`), in-progress uploads (`tmp/`), Data Protection keys (`data-protection-keys/`), OpenID/OAuth keys (`oidc-keys/`), self-signed internal TLS certificate (`certs/`), default-user-content template (`default-user-content/`) | **All files lost permanently**; everyone logged out; API tokens invalid; template resets |
| `dotnetcloud-db`   | `db`          | `/var/lib/postgresql/data` | The PostgreSQL database: users, organizations, settings, file metadata, chat, calendar, notes, contacts, and other module data                                                                                                                               | **All users and settings lost**; file metadata gone                                      |
| `dotnetcloud-logs` | `dotnetcloud` | `/app/logs`                | Server log files                                                                                                                                                                                                                                             | Logs lost (not user data)                                                                |

> **Back up `dotnetcloud-data` and `dotnetcloud-db` together.** `dotnetcloud-data` holds the bytes of your files and the keys that protect logins; `dotnetcloud-db` holds the records that point at those bytes. Restoring only one leaves files missing or orphaned.

### Where Are Volumes Stored on Disk?

Docker manages volume storage automatically. To see the details of a volume:

```bash
docker volume inspect dotnetcloud-data
```

The `Mountpoint` field shows the physical path on the host machine. On Linux this is normally under `/var/lib/docker/volumes/`. On Docker Desktop (Windows/macOS), volumes live inside Docker's internal virtual machine, so the `Mountpoint` path is not visible in File Explorer/Finder — use the backup commands below rather than browsing for the files.

### Do Not Delete These

```bash
# ⚠️ DANGER — deletes ALL data in the volume
docker volume rm dotnetcloud-data
docker volume rm dotnetcloud-db

# ⚠️ DANGER — deletes every unused volume on this Docker host
docker volume prune
docker system prune --volumes
```

Plain `docker system prune` (without `--volumes`) and `docker image prune` are safe — they clean unused images/networks/build cache and do not touch volumes.

---

## Backing Up and Restoring

Backups are your safety net against mistakes, disk failure, and failed upgrades. A complete DotNetCloud backup needs **both** the database dump and the `/app/data` volume contents. The full backup guide is [Backup & Restore](../BACKUP.md); the steps below cover the Docker pieces.

### Backup (works on Windows, macOS, and Linux)

Run these from your compose folder.

```bash
# 1. Stop the app and database so files are not changing during the backup
docker compose stop

# 2. Start only the database to produce a consistent dump
docker compose start db
docker compose ps        # wait until db shows healthy

# 3. Dump the database to a file inside the container, then copy it out
docker exec -u postgres dotnetcloud-db pg_dump -U dotnetcloud -Fc -d dotnetcloud -f /tmp/dotnetcloud-db.dump
docker cp dotnetcloud-db:/tmp/dotnetcloud-db.dump ./dotnetcloud-db-2026-12-18.dump

# 4. Copy the application data directory out of the (stopped) app container
docker cp dotnetcloud:/app/data ./dotnetcloud-data-backup

# 5. Stop the database again and bring everything back up
docker compose stop db
docker compose start
```

You should now have two things in your current folder:

- `dotnetcloud-db-2026-12-18.dump` — the PostgreSQL dump (users, settings, metadata, everything in the database)
- `dotnetcloud-data-backup/` — the contents of `/app/data` (file storage, keys, certificate, template)

Copy them somewhere off the machine (another disk, a NAS, a cloud drive) and keep several dated copies. The dump and the data folder are a matched pair — back them up together. If you use bind mounts, you can copy the host folders directly instead of `docker cp`, but still stop the containers and still dump the database.

> **Tip (Linux/macOS):** for a single compressed archive of a named volume, find its mount point with `docker volume inspect dotnetcloud-data` and use `sudo tar -I pigz -czf ~/dotnetcloud-data.tar.gz -C <mountpoint> .` (install `pigz` first — it is much faster than `gzip`).

### Restore

> **Stop and think first.** Restoring an older database against newer files (or vice versa) produces missing or broken files. Restore the database dump and the data folder **from the same backup** together.

If you are restoring onto a fresh machine (or after `docker compose down` removed the containers), create the containers and volumes first without starting them:

```bash
docker compose create
```

Then restore:

```bash
# 1. Put the app data back into the dotnetcloud-data volume (works even while the container is stopped)
docker cp ./dotnetcloud-data-backup/. dotnetcloud:/app/data

# 2. Start the database and wait for it to be healthy
docker compose start db
docker compose ps

# 3. Copy the dump in and restore it
docker cp ./dotnetcloud-db-2026-12-18.dump dotnetcloud-db:/tmp/dotnetcloud-db.dump
docker exec -u postgres dotnetcloud-db pg_restore -U dotnetcloud -d dotnetcloud --clean --if-exists /tmp/dotnetcloud-db.dump

# 4. Start the app
docker compose start dotnetcloud
docker compose ps
```

Log in with the account you had when the backup was taken. If you had removed the admin environment variables earlier, keep them removed — your users are in the restored database.

> **Note:** stop the app (`docker compose stop dotnetcloud`) before restoring the database over an existing installation, so no process is holding connections to the database.

---

## Updating DotNetCloud

When a new version of DotNetCloud is released:

```bash
# Back up first (see Backing Up and Restoring above)

# Pull the latest image
docker compose pull

# Recreate the containers with the new image (volumes stay attached; database migrations run on startup)
docker compose up -d

# Verify
docker compose ps
docker compose logs -f dotnetcloud --tail=50
curl http://localhost:8080/health/live
```

That's it. Database migrations run automatically on startup. Your data, files, and settings are preserved because they live in the volumes — **as long as you never add `-v` to `down` and keep the volume mounts in the compose file**.

> **Tip:** Always back up before updating (see above). If something goes wrong, you can restore the backup.

### Pinning a Specific Version

If you prefer to control exactly which version you're running, change the image tag in `docker-compose.yml`:

```yaml
image: dotnetcloud/server:1.2.0 # Pin to specific version
```

Then run `docker compose up -d` to switch to that version.

### Rolling Back

Change the image tag back to the previous version and run `docker compose up -d`. Database migrations may not be reversible, so if the older version fails to start against a newer database, restore the database backup taken before the update (along with the matching data backup).

---

## Adding HTTPS

Docker runs DotNetCloud on plain HTTP on port 8080 for convenience. For access from the internet, put HTTPS in front of it. You have two options:

### Option A: Reverse Proxy (Recommended)

Put a reverse proxy (nginx, Caddy, Apache) in front of DotNetCloud. The proxy handles HTTPS certificates; DotNetCloud stays on HTTP internally.

This is the standard approach for production deployments. See:

- [Reverse Proxy Beginner Guide](REVERSE_PROXY_BEGINNER_GUIDE.md) — step-by-step Apache or Caddy setup
- [Full Installation Guide — Reverse Proxy section](INSTALLATION.md#reverse-proxy-configuration) — nginx, Apache, and IIS examples

The proxy connects to `http://localhost:8080` (or whatever host port you mapped), or to `http://dotnetcloud:8080` if the proxy runs as another container in the same compose project.

> **If the proxy runs in Docker too**, it must be on the same Docker network as the `dotnetcloud` service (Compose puts services in the same file on one network automatically). Use the service name `dotnetcloud` and container port `8080` — not `localhost`.

### Option B: Caddy as a Docker Sidecar

The simplest all-Docker solution is adding Caddy to your compose file. Caddy automatically provisions HTTPS certificates via Let's Encrypt.

Add this `caddy` service to `docker-compose.yml`:

```yaml
caddy:
  image: caddy:2-alpine
  container_name: dotnetcloud-caddy
  restart: unless-stopped
  ports:
    - "80:80"
    - "443:443"
  volumes:
    - ./Caddyfile:/etc/caddy/Caddyfile:ro
    - caddy-data:/data
    - caddy-config:/config
  depends_on:
    - dotnetcloud
```

And add the Caddy volumes at the bottom, next to the DotNetCloud volumes:

```yaml
volumes:
  dotnetcloud-data:
    name: dotnetcloud-data
  dotnetcloud-db:
    name: dotnetcloud-db
  dotnetcloud-logs:
    name: dotnetcloud-logs
  caddy-data:
    name: caddy-data
  caddy-config:
    name: caddy-config
```

Create a `Caddyfile` in the same folder:

```
cloud.example.com {
    reverse_proxy dotnetcloud:8080
}
```

Replace `cloud.example.com` with your actual domain. Caddy will automatically get a Let's Encrypt certificate for that domain.

> **Requirements:** Your domain must point to your server's public IP, and ports 80 and 443 must be open on your firewall and forwarded to this machine.

When using the Caddy sidecar, remove the `ports: - "8080:8080"` line from the `dotnetcloud` service — you'll access DotNetCloud through Caddy instead. (Keep it if you still want direct LAN access on 8080.)

> **Back up the Caddy volumes too.** Caddy stores its certificates and account keys in `caddy-data`; losing it means re-issuing certificates (and Let's Encrypt has rate limits). Add it to your backup routine.

---

## Troubleshooting

### Container Won't Start or Keeps Restarting

```bash
# Check what's happening
docker compose logs --tail=100 dotnetcloud
docker compose logs --tail=100 db
docker compose ps
```

Common causes:

- **Database not ready yet or unhealthy:** DotNetCloud waits for PostgreSQL's health check, but if the database fails to start, DotNetCloud can't start either. Check `docker compose logs db`.
- **Port already in use:** If port 8080 is taken, change the host side of the port mapping in `docker-compose.yml` (e.g., `"9090:8080"`) and use `http://localhost:9090`.
- **Password mismatch:** The password in `ConnectionStrings__DefaultConnection` must match `POSTGRES_PASSWORD`.
- **Database provider missing:** Make sure `Database__Provider: postgresql` is in the app environment when using the PostgreSQL service.
- **Storage path not writable:** If you set `Files__StoragePath` to a custom path or use bind mounts, make sure that path is inside a mounted volume and writable by the container.

### "Connection Refused" in Browser

1. Verify containers are running: `docker compose ps`
2. Wait for the app to show `(healthy)` (the first check can take up to ~30 seconds)
3. Try `http://localhost:8080/health/live` — if this returns `Healthy`, the server is working
4. If accessing from another device, check that the port mapping is `"8080:8080"` and your firewall allows port 8080 on the host
5. Check the logs: `docker compose logs --tail=100 dotnetcloud`

### I Can't Log In / No Admin Account Exists

- Confirm the three `DotNetCloud__Admin*` variables are set in the compose file and run `docker compose up -d` (if the database has zero users, the admin is created on the next start).
- Check `docker compose config` to see the environment values Compose will pass. Ensure there are no typos in variable names (`DotNetCloud__AdminUsername`, not `DotNetCloud_AdminUsername` — two underscores).
- Check the app logs for `Admin user created` or `No admin credentials provided`.
- The password must meet the policy: at least 8 characters with uppercase, lowercase, digit, and symbol.
- If users already exist, the seeder does nothing; use an existing admin account or restore a backup.

### My Data Disappears When Docker Restarts or Updates

Run through this checklist, in order:

```bash
# Are the volumes actually attached?
docker inspect dotnetcloud
# Look for Mounts with Destination /app/data

# What volumes exist? Do their names match the compose file?
docker volume ls
docker compose config
```

- **Did you only use `docker compose restart` before?** The real test is `docker compose down` then `docker compose up -d`; if data disappears after _that_, the volume mount is wrong.
- **Is the volume mounted at `/app/data`?** Mounting `/data` or `/var/lib/dotnetcloud` does nothing for the container.
- **Did you run Compose from a different folder, or rename the folder?** Look for prefixed volumes like `<folder>_dotnetcloud-data`. Your old data is probably still there in that volume. Either set `name:` to the old volume name or copy its contents into the new volume before starting.
- **Did you run `docker compose down -v`, `docker volume prune`, or `docker system prune --volumes`?** Those delete volumes permanently. Restore from your latest backup.
- **Did you edit the compose file and remove/rename the volume `name:` entries?** Compose then uses new empty volumes.
- **Is the data still on disk but not showing in the app?** Check you did not restore only the database or only the data folder — restore both from the same backup.

### Data Is Still There on Disk, but Files Are Missing in the App

This usually means the database and `/app/data` are out of sync (for example, one volume was restored without the other, or the app was started with a fresh database against old files). Restore both from the same backup. Back up both together in future.

### Permission Denied (Bind Mounts on Linux)

The DotNetCloud container runs as user ID 1654. If you see "permission denied" or uploads fail with bind mounts:

```bash
sudo chown -R 1654:1654 ./data ./logs
```

Also make sure the host folders exist before starting. For PostgreSQL bind mounts, Docker's official image sets ownership of its data directory itself on first start; if you pre-created `./db-data` with restrictive permissions, remove it and let the container create it, or check `docker compose logs db`.

### Database Connection Errors

```bash
# Check container status
docker compose ps

# Check database logs
docker compose logs db

# Test inside the database container
docker exec dotnetcloud-db pg_isready -U dotnetcloud -d dotnetcloud
```

Make sure `POSTGRES_PASSWORD` and the `Password=` part of `ConnectionStrings__DefaultConnection` are identical, and that `Database__Provider` is `postgresql`.

### Out of Disk Space

```bash
# See how much space Docker is using
docker system df

# Remove unused images and build cache (safe to run; does not delete volumes)
docker image prune
docker system prune
```

> **Warning:** `docker system prune` removes unused containers, networks, images and build cache. It does **not** remove volumes, but adding `--volumes` (or running `docker volume prune`) **does** — never use those on a host where you keep important volumes. Clean old backups and unused images instead.

### Need to Start Over Completely

If something is badly broken and you want a clean slate — and you understand this erases everything:

```bash
# Stop and remove containers AND all data
docker compose down -v

# Start fresh (creates brand-new empty volumes)
docker compose up -d
```

> **⚠️ This permanently deletes all your files, users, and settings.** Only do this if you have a backup or truly want to start over. If you just want to remove the containers but keep the data, use `docker compose down` **without** `-v`.

---

## Next Steps

- [Server Configuration](CONFIGURATION.md) — customize logging, rate limiting, CORS, telemetry, and more
- [Collabora Administration](../COLLABORA.md) — enable browser-based document editing
- [Files Module Configuration](../CONFIGURATION.md) — quotas, trash retention, storage settings
- [Backup & Restore](../BACKUP.md) — schedule automatic backups
- [Upgrading Guide](UPGRADING.md) — version compatibility and rollback procedures
- [Docker Setup Guide (developers)](../../development/DOCKER_SETUP.md) — running databases and a dev build with Docker Compose

---

## Related Documentation

- [Full Installation Guide](INSTALLATION.md) — covers Linux bare-metal, Windows, and Docker
- [Reverse Proxy Beginner Guide](REVERSE_PROXY_BEGINNER_GUIDE.md) — Apache and Caddy setup
- [Architecture Overview](../../architecture/ARCHITECTURE.md) — how DotNetCloud works internally
