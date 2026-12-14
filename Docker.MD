# Running HQ MCP Gateway with Docker

This guide explains how to build and run the application in Docker on Windows and Linux.

## Files

| File | Purpose |
|------|---------|
| `Dockerfile` | Multi-stage build (.NET 10 SDK -> ASP.NET 10 runtime). |
| `docker-compose.yml` | Builds the image, maps port 8080, mounts a data volume. |
| `docker-run.ps1` | PowerShell helper: build and start with compose. |
| `.dockerignore` | Excludes build output and repo metadata from the build context. |

The container listens on port **8080** (HTTP).

---

## Windows

### 1. Install prerequisites
1. Enable WSL 2: open PowerShell as Administrator and run `wsl --install`, then reboot.
2. Install [Docker Desktop for Windows](https://www.docker.com/products/docker-desktop/). Keep "Use WSL 2 based engine" enabled.
3. Start Docker Desktop and wait until it reports "Engine running".
4. Verify:
   ```powershell
   docker --version
   docker compose version
   ```

### 2. Get the source
```powershell
git clone https://github.com/FairfieldTekLLC/McpGateway.git
cd McpGateway
```

### 3. Build and start
Option A - helper script:
```powershell
./docker-run.ps1
```
(Add `-NoCache` for a clean rebuild. If scripts are blocked, run `Set-ExecutionPolicy -Scope Process Bypass` first.)

Option B - compose directly:
```powershell
docker compose up -d --build
```

### 4. Verify
```powershell
docker compose ps
docker compose logs -f mcpgateway
```
Browse to <http://localhost:8080>.

### 5. Stop / update
```powershell
docker compose down                 # stop (keeps data volume)
git pull; docker compose up -d --build   # update
```

---

## Linux

### 1. Install prerequisites (Ubuntu/Debian example)
```bash
sudo apt-get update
sudo apt-get install -y ca-certificates curl git
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER      # log out and back in afterwards
```
For other distributions see <https://docs.docker.com/engine/install/>.

Verify:
```bash
docker --version
docker compose version
```

### 2. Get the source
```bash
git clone https://github.com/FairfieldTekLLC/McpGateway.git
cd McpGateway
```

### 3. Build and start
```bash
docker compose up -d --build
```

### 4. Verify
```bash
docker compose ps
docker compose logs -f mcpgateway
curl -I http://localhost:8080
```

### 5. Stop / update
```bash
docker compose down
git pull && docker compose up -d --build
```

### Optional: start on boot
```bash
sudo systemctl enable docker
```
and add `restart: unless-stopped` to the service in `docker-compose.yml`.

---

## Configuration

Override settings from `appsettings.json` with environment variables in `docker-compose.yml`. Use `__` for nested keys:

```yaml
environment:
  ASPNETCORE_ENVIRONMENT: Production
  ConnectionStrings__DefaultConnection: "Server=...;Database=...;"
```

Check `appsettings.json` for the actual key names.

### Certificates
The `.pfx` files in the project are copied into the image at build time. For production, do not bake secrets into images. Mount them instead:

```yaml
volumes:
  - ./certs:/app/certs:ro
```
and point the configuration at `/app/certs/<file>.pfx`.

### Data persistence
The named volume `mcpgateway-data` is mounted at `/app/data`. If you use SQLite, set its file path under `/app/data` so data survives container recreation. The container runs as a non-root user; the volume must be writable by it.

### HTTPS
The container serves HTTP only. For HTTPS, put a reverse proxy (nginx, Traefik, Caddy) in front, or configure Kestrel certificates. If OpenIddict/Entra redirect URIs are used, make sure they match the public URL.

### Changing the port
Edit the port mapping in `docker-compose.yml`, e.g. `"9090:8080"`.

---

## Running without Compose

```bash
docker build -t hq-mcpgateway .
docker run -d --name mcpgateway -p 8080:8080 -v mcpgateway-data:/app/data hq-mcpgateway
```
(On Windows PowerShell the commands are identical.)

## Troubleshooting

| Symptom | Fix |
|---------|-----|
| `docker: command not found` | Install Docker / restart the shell. |
| `permission denied` on Linux | Add your user to the `docker` group and re-login, or use `sudo`. |
| Port 8080 already in use | Change the host port in `docker-compose.yml`. |
| Container exits immediately | Run `docker compose logs mcpgateway`; usually a configuration or certificate error. |
| Cannot write to database/data | Ensure the path is under `/app/data` and the volume is writable. |
