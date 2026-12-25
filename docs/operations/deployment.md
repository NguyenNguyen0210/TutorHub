# Deployment

[Back to TutorHub](../../README.md) | [Docs Hub](../README.md) | [Configuration](../development/setup.md)

The web application is deployed at **[https://tutorhub.id.vn/](https://tutorhub.id.vn/)**.

## Production containers

Copy the production template and fill in its required values before starting the stack:

```powershell
Copy-Item .env.production.example .env.production
docker compose -f docker-compose.prod.yml --env-file .env.production up -d --build
```

This starts the API, PostgreSQL, and Redis; host the frontend separately. From `frontend`, set the production `VITE_*` variables (`VITE_API_BASE_URL`, optional `VITE_REALTIME_HUB_URL`, and `VITE_GOOGLE_CLIENT_ID` matching backend `GOOGLE_CLIENT_ID` if Google sign-in is enabled; also register `<frontend-origin>/auth/google/callback` in Google Cloud Console Authorized redirect URIs) and run `npm ci` followed by `npm run build`. Publish `dist/` to a static host with an SPA fallback to `index.html`, and route HTTPS traffic to the API through your reverse proxy.

Run one API replica. SignalR delivers chat and notifications only to clients connected to that process. Before scaling out, configure cross-instance delivery and test clients on separate replicas.

The API exposes host port `8080` by default; set `API_PORT` to change it. PostgreSQL and Redis stay on the internal container network.

[Production Compose](../../docker-compose.prod.yml) and the [production environment template](../../.env.production.example) provide the deployment configuration starting point.

- Outside Development, provide configuration through deployment environment variables, including valid SMTP and allowed browser origins. Swagger is Development-only.
- Audit logs and VNPay requests use the API connection's remote IP address. When a reverse proxy connects to the API, this is the proxy's address.
- Configure your reverse proxy (Nginx, Cloudflare, Render, Railway) to strip or redact the `access_token` query parameter from access logs on `/hubs/*` WebSocket handshakes; application logs already omit query strings (`IncludeQueryInRequestPath = false`).
- Use `/health/ready` for readiness and `/health/live` for process liveness. Docker keeps the API healthy when only Redis is degraded (HTTP 200).

## Continuous integration

GitHub Actions runs backend build/tests and frontend lint/tests/build on pushes and pull requests to `main`. The workflow validates changes; deployment is performed separately.
