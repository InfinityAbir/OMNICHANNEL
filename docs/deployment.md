# Deployment

## Environments

Development, Testing, Staging, Production (PRD §82). Never use production credentials in
development; never use real customer data in tests unless anonymized and authorized.

## Production: Render

Hosting target: [Render](https://render.com). One Docker web service serves both the API and the
built Angular SPA from a single origin (see `Dockerfile` and `Program.cs`'s
`app.MapFallbackToFile("index.html")`) — no separate static site, no cross-origin CORS/SignalR
config needed between frontend and backend. Postgres is external to the Blueprint: the live
deployment uses [Neon](https://neon.com), but any standard Postgres provider (including Render
Postgres) works. Connection strings are supplied as secrets in the service's Environment:
`ConnectionStrings__Default` for normal queries, and (for Neon) `ConnectionStrings__Migrations`
for startup migrations. `render.yaml` no longer declares a database, so re-applying the Blueprint
cannot accidentally provision a second, unused one.

### Database: Neon (recommended here)

Render's Free Postgres expires 30 days after creation and is deleted 14 days later, taking all
data with it — which is what took the live service down. Neon's serverless Postgres does not have
that 30-day cliff, so it is the recommended database for this deployment.

1. Sign up at [neon.com](https://neon.com) and create a project. Pick a compute region close to
   the Render web service (Oregon) for lower latency; cross-region access works but is slower.
2. Use the default database (`neondb`) or create one in the Neon console. The startup migration
   runs `CREATE EXTENSION IF NOT EXISTS vector;`, and Neon supports pgvector on every plan — no
   manual extension step is needed.
3. In the Neon dashboard, copy **both** connection strings for the `production` branch:
   - **Pooled** (`DATABASE_URL`, host contains `-pooler`) — normal application traffic. Npgsql
     pools on top of it.
   - **Direct** (`DATABASE_URL_UNPOOLED`, no `-pooler`) — EF migrations, which need session-level
     operations PgBouncer cannot provide.

   Both URI and keyword=value forms work, e.g. URI
   `postgresql://user:password@ep-xxx.us-west-2.aws.neon.tech/neondb?sslmode=require` or keyword
   form `Host=ep-xxx.us-west-2.aws.neon.tech;Port=5432;Database=neondb;Username=user;Password=...;SSL Mode=Require`.

   `Program.cs` converts the URI form to Npgsql's keyword=value form and preserves query options
   such as `sslmode` and `channel_binding`. Keep the password only in Render's Environment — never
   in the repository, an `.env` file committed to git, or logs.
4. Neon's free compute scales to zero when idle and wakes on the next connection. A first visit
   after inactivity can therefore take a few extra seconds to wake both the Render web service and
   the database; that is normal, not a crash.

Local Neon CLI workflow (already set up in this repo):

```bash
neon init -y --agent opencode --org-id <org> --project-id <project> --branch production --services postgres
neon deploy --env .env.local
```

`neon init` writes the branch config `neon.ts` and a git-ignored `.neon` pointer; `neon deploy`
pulls the branch variables into `.env.local` (also git-ignored). The API loads the nearest
`.env.local` at startup for local `dotnet run` (real environment variables and Render secrets
still win). It maps Neon's `DATABASE_URL` to `ConnectionStrings:Default` (pooled endpoint for
normal queries) and `DATABASE_URL_UNPOOLED` to `ConnectionStrings:Migrations` (direct endpoint —
EF migrations need session-level operations that PgBouncer cannot provide). Explicitly set app
keys always win, so the Render environment variable can override either mapping. Never commit or
paste these values.

### First deploy

1. In the Render dashboard: **New** → **Blueprint** → connect this repo (`InfinityAbir/OMNICHANNEL`).
   Render reads `render.yaml` at the repo root and shows a plan with the single `omnichannel` web
   service. (If you prefer Render Postgres, see the commented-out `databases:` block in
   `render.yaml` and the `fromDatabase` snippet there.)
2. Render prompts for the secrets marked `sync: false` in `render.yaml` before the first deploy:
   - `ConnectionStrings__Default` — Neon's pooled string (`DATABASE_URL`), or a Render Postgres
     Internal Database URL if you use Render Postgres instead.
   - `ConnectionStrings__Migrations` — Neon's direct string (`DATABASE_URL_UNPOOLED`). Leave this
     unset for Render Postgres.
   - `Ai__Groq__ApiKey` — the platform's own default Groq key (get one at
     [console.groq.com/keys](https://console.groq.com/keys)). Optional: leave blank and every
     tenant must configure their own AI provider (Settings → AI Provider) before Suggest/Auto-Reply
     works for them — see ADR-0027.
   - `Smtp__Username`, `Smtp__Password`, `Smtp__FromAddress` — the platform's own default SMTP
     account (e.g. a Gmail address with an app password). Optional, same fallback logic: leave
     blank and every tenant must configure their own SMTP (Settings → Email) before transactional
     email works for them.
   - `Jwt__SigningKey` is NOT prompted — Render generates a strong random value for it
     automatically (`generateValue: true` in `render.yaml`).
3. Click **Apply**. Render builds the Docker image (multi-stage: Angular build → .NET publish →
   ASP.NET Core runtime) and starts the web service. `RunMigrationsOnStartup` is `true` by default,
   so the app applies all EF Core migrations itself on this first boot — nothing to run by hand.
4. Once the service shows "Live", open its URL. `/health/live` is the health check Render polls;
   the app itself (Angular SPA) is served at `/`.

For an existing service, do **not** re-apply the Blueprint to change the database: edit
`ConnectionStrings__Default` and (for Neon) `ConnectionStrings__Migrations` in the service's
**Environment** tab and trigger a manual deploy.

### Demo workspace data (optional)

For a recruiter/review deployment, set `Demo__Enabled=true` plus `Demo__Email` and
`Demo__Password` in the service's Environment (a password of at least 10 characters with upper,
lower, digit and symbol — see PRD §13). On startup the app creates the "Acme Support" demo tenant,
owner account, contacts, conversations with messages/tags, knowledge documents, automation rules
and saved replies through the normal registration flow. It is idempotent by demo email, so
redeploys do not duplicate rows. Keep the flag off for real deployments and share demo credentials
privately — never commit them.

### Subsequent deploys

Push to `main` (or whatever branch the service is connected to) — Render rebuilds and redeploys
automatically. `RunMigrationsOnStartup=true` means any new EF Core migration in that push is
applied on startup, same as the first deploy.

### Rotating the JWT signing key

The signing key ring lives in Postgres (ADR-0029), not `render.yaml`'s `Jwt__SigningKey` — that
value is only ever used once, to seed the very first key on a brand-new database. To rotate (e.g.
after a suspected token compromise, or on a periodic policy):

1. Open a shell into the running `omnichannel` service (Render dashboard → the service → **Shell**).
2. Run: `dotnet Omnichannel.Api.dll --rotate-jwt-key`
3. It prints the new/retired key ids and how long the old key stays valid for (default: 1 hour —
   set `Jwt:KeyRotationOverlapHours` to change it). No redeploy, no restart — every running
   instance picks up the new key ring within ~60 seconds (`JwtSigningKeyRefreshService`'s poll
   interval), and already-issued access tokens keep working until the overlap window ends.

This deliberately has no HTTP endpoint — see ADR-0029 for why (no cross-tenant admin role exists
in this app, so rotation stays an operator-only, shell-level action).

### Why a single combined service (not a separate static site)

The Angular frontend calls the API via relative `/api/...` paths (see `web/proxy.conf.json` for
the local-dev equivalent) — same-origin in production only if both are served from the same
place. Two separate Render services (a Static Site for `web/` + a Web Service for the API) would
need an absolute API base URL baked into the Angular build, a CORS allowlist entry for the static
site's origin, and cross-origin SignalR negotiation for the realtime hubs. Serving the SPA's build
output as static files from the same ASP.NET Core process avoids all of that — one Render service,
one bill, one origin, and the existing `Cors:AllowedOrigins` config (already deny-by-default) needs
no change for this deployment shape. The widget embed (loaded on arbitrary third-party sites) is
unaffected — it already has its own, separately-justified wildcard CORS policy (`WidgetEmbed`).

### Why Data Protection keys are stored in Postgres, not the container filesystem

`ITenantSecretStore` (ADR-0027) and `ChannelCredential` (ADR-0016) both encrypt at rest via
ASP.NET Core's Data Protection API. Its default key-ring storage is the local filesystem, which on
Render (and most container platforms) is ephemeral — every redeploy or restart would otherwise
mint a fresh key ring and permanently strand every previously-encrypted secret. `EfXmlRepository`
(`src/Omnichannel.Infrastructure/Security/`) persists the key ring in the `data_protection_keys`
table instead, so it survives redeploys. Verified live: encrypted an AI provider key in one
container, killed that container entirely (not just restarted — a fresh container from the same
image, simulating a real redeploy), and confirmed a second container could still decrypt it
(`POST /api/v1/ai/provider-settings/test` returned a clean network-layer response, not a
decryption error).

### What isn't set up yet

- No automated database backup job in this repo. Choose a database plan with a retention window
  appropriate for the data you store (Neon/Render Postgres paid tiers offer point-in-time recovery;
  their free tiers do not) — see `docs/disaster-recovery.md`. Losing the database also loses the
  JWT signing key ring and Data Protection keys, so all sessions and encrypted tenant secrets
  become invalid even if the schema is recreated.
- No custom domain configured (Render issues a `*.onrender.com` URL by default; adding a custom
  domain is a Render dashboard step, not a code change).
- No horizontal scaling — a single instance is enough for the current traffic level; the global
  rate limiter (Phase 15) is in-memory and would need a shared store (Redis) if this ever runs as
  more than one instance behind a load balancer.

## Local development

```bash
cp .env.example .env        # fill in values, never commit .env
docker compose up -d postgres
dotnet build
dotnet test
cd web && npm ci && ng serve
```

API: http://localhost:5068 (http profile) — see `src/Omnichannel.Api/Properties/launchSettings.json`.
Angular: http://localhost:4200.
