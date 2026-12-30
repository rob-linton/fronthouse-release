# FrontHouse Admin Dashboard

A Flutter web admin dashboard for managing fh-client tenants, domains, routes, and viewing real-time metrics.

## Review scope

The web UI and Dart service are a development implementation. For an independent demonstration without Redis, use the [Rust loopback demo](../README.md#reproduce-a-failure-on-loopback). The proxy checks do not verify this dashboard.

## Features

- **Dual Authentication**: Tenant login (ID + password) or super-admin access ✅
- **Tenant Management**: Full CRUD for tenants with metadata, config, and quotas ✅
- **Domain Registry**: Register domains with DNS CNAME verification ✅
- **Route Editor**: Visual route configuration with upstream management ✅
- **Config & Quota Editor**: Load balancer config and resource quota management ✅
- **API Key Management**: Create, view, and revoke API keys with secure one-time display ✅
- **Real-Time Metrics**: Live dashboard with animated charts ✅
- **Raw Key Browser**: Direct Redis access for super-admins with key viewing, editing, and command execution ✅
- **Dark/Light Themes**: Modern UI inspired by Cloudflare/Vercel ✅
- **Keyboard Shortcuts**: Command palette (⌘K), quick navigation, and help overlay ✅
- **Error Handling**: User-friendly error messages, retry logic, and toast notifications ✅
- **Loading States**: Animated skeleton loaders for better perceived performance ✅

## Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                     fh-admin (Single Package)                   │
├─────────────────────────────────────────────────────────────────┤
│  Flutter Web App        ◄──── HTTP    ────►    Dart Backend    │
│  (Admin Dashboard)                              (shelf + redis) │
└─────────────────────────────────────────────────────────────────┘
                                                       │
                                                       ▼ TCP
                                                    Redis
```

The app bundles a Dart backend (using shelf) because Flutter web cannot connect directly to Redis.

## Local checks

The checked-in lockfile was resolved with Flutter 3.44.2 and Dart 3.12.2. Run the following from `fh-admin/` to reproduce that setup before connecting the application to data.

```sh
flutter pub get --enforce-lockfile
flutter analyze --no-pub
flutter test --no-pub test/widget_test.dart test/api_client_test.dart
flutter build web --no-pub
```

With a populated package cache, add `--offline` to the first command. The project still declares Dart `^3.9.2`. Other compatible Flutter releases can pin different versions of SDK dependencies. Use ordinary `flutter pub get` on those releases and review any local lockfile changes.

The tests exercise tenant models and verify that a mocked login keeps request and response bodies out of console logs. The web build creates static assets in `build/web`. These checks run without a Redis instance or real credentials.

## Local server

The [launcher](bin/server.dart) starts the [Shelf service](server/server.dart) on IPv4 loopback and serves the built web app. Set `SUPER_PASSWORD` to a fresh secret in your environment. Use a dedicated disposable Redis instance on loopback. The administrative browser includes Redis writes and raw commands. Do not point it at a database with real data.

```sh
# With SUPER_PASSWORD already set and the web app built
REDIS_URL=redis://127.0.0.1:6379 PORT=8888 dart run bin/server.dart
```

Open `http://127.0.0.1:8888`. Stop the server with Ctrl+C. The launcher accepts environment variables only. Set `REDIS_URL` to `redis://127.0.0.1:PORT` for a dedicated instance on a different local port. No password or remote address is accepted in that URL. The optional `./start.sh --dev` workflow assumes ports 3000 and 8888. These are development instructions. The complete UI and Redis integration remain unverified.

## Project Structure

```
fh-admin/
├── bin/
│   └── server.dart              # Backend entry point
├── server/
│   ├── server.dart              # Shelf server setup
│   ├── redis_service.dart       # Redis operations
│   ├── auth_service.dart        # JWT + bcrypt auth
│   ├── handlers/                # REST API handlers
│   │   ├── auth_handlers.dart
│   │   ├── tenant_handlers.dart
│   │   ├── domain_handlers.dart
│   │   ├── route_handlers.dart
│   │   ├── config_handlers.dart
│   │   ├── metrics_handlers.dart
│   │   └── raw_handlers.dart
│   └── middleware/              # Auth, CORS middleware
├── lib/
│   ├── main.dart                # Flutter entry
│   ├── app.dart                 # Router, app shell
│   ├── models/
│   │   ├── tenant.dart          # Tenant, TenantRoute, Upstream
│   │   └── domain.dart          # Domain model
│   ├── providers/
│   │   ├── auth_provider.dart   # Auth state management
│   │   ├── tenant_provider.dart # Tenant CRUD state
│   │   ├── domain_provider.dart # Domain CRUD & verification
│   │   ├── route_provider.dart  # Route CRUD & editing
│   │   ├── config_provider.dart # Config, Quota & API Keys state
│   │   ├── metrics_provider.dart # Metrics state & auto-refresh
│   │   └── raw_browser_provider.dart # Raw key browser state
│   ├── services/
│   │   ├── api_client.dart      # REST API client
│   │   └── api_error_handler.dart # Error mapping & retry logic
│   └── ui/
│       ├── theme/
│       │   └── app_theme.dart   # Dark/light themes
│       ├── widgets/
│       │   ├── sidebar.dart     # Navigation sidebar
│       │   ├── status_badge.dart
│       │   ├── confirmation_dialog.dart
│       │   ├── stat_card.dart   # Animated metric cards
│       │   ├── time_series_chart.dart  # Line charts
│       │   ├── donut_chart.dart # Status code pie chart
│       │   ├── error_boundary.dart # Global error handling
│       │   ├── keyboard_shortcuts.dart # Shortcuts & command palette
│       │   └── skeleton_loader.dart # Loading state skeletons
│       └── screens/
│           ├── login_screen.dart
│           ├── dashboard_screen.dart
│           ├── tenants/
│           │   ├── tenant_list_screen.dart
│           │   ├── tenant_detail_screen.dart
│           │   └── tenant_create_screen.dart
│           ├── domains/
│           │   └── domain_list_screen.dart
│           ├── routes/
│           │   ├── route_list_screen.dart
│           │   └── route_editor_screen.dart
│           ├── metrics/
│           │   └── metrics_dashboard_screen.dart
│           └── admin/
│               └── raw_key_browser_screen.dart
└── web/
    └── index.html
```

## Authentication

### Tenant Login
Users log in with their tenant ID and password. Passwords are stored as bcrypt hashes in Redis at `fh:tenant:{id}:password`.

### Super Admin
A master password (set through `SUPER_PASSWORD`) grants access to all tenants and admin features.

## Screens

### Dashboard
- Welcome message with tenant context
- Stat cards with live metrics (for tenant admins)
- Quick action buttons with navigation
- Getting started guide

### Tenants (Super-Admin Only)
- Searchable/filterable list with status badges
- Create wizard: 3-step process (ID → Password → Metadata)
- Detail view with tabs: Overview, Routes, Domains, Config, Metadata
- Inline metadata editing
- Enable/disable toggle, status change

### Domains
- Global domain registry with tenant ownership
- Add domain with validation
- DNS CNAME verification workflow
- Copy-to-clipboard for DNS records
- Transfer domain support

### Routes
- Tenant selector for super-admin
- Visual route editor with:
  - Host and path prefix configuration
  - Priority slider (0-1000)
  - Multiple upstreams with weighted load balancing
  - Health check configuration
  - Enable/disable toggle

### Config & Quota (in Tenant Detail > Config Tab)
- **Load Balancer Config**: Edit config fields with descriptions and default values
  - Dead upstream cooldown, failures until dead
  - Health check timeout and interval
  - Max retries, max body size
- **Quotas**: Resource limits with inline editing
  - Max routes, max domains, max RPS
  - Max API keys, max bandwidth
- **API Keys**: Full key lifecycle management
  - Create keys with optional names
  - Secure one-time key display with copy button
  - View creation date and last used timestamp
  - Revoke keys with confirmation

### Metrics Dashboard
- Tenant selector for super-admin
- Period selector (1h, 6h, 24h, 7d)
- Auto-refresh every 30 seconds
- **Stat Cards** with animations:
  - Total Requests (with sparkline)
  - Error Rate
  - Average Latency
  - Active Connections / WebSockets
- **Time Series Chart**: Requests over time with animated drawing
- **Status Code Donut Chart**: 2xx/3xx/4xx/5xx breakdown
- **Top Routes**: Bar chart showing request counts per route
- **Recent Errors**: Live error log with status codes and timestamps

### Raw Key Browser (Super-Admin Only)
- Direct Redis key access with pattern-based search
- Key list with type-based icons (routes, domains, config, etc.)
- Value viewer supporting all Redis types:
  - **String**: Pretty-printed JSON, copy to clipboard
  - **Hash**: Field/value table display
  - **List**: Indexed item display
  - **Set**: Chip-based member display
  - **Sorted Set**: Score + member table
- Raw command execution with history
- Key deletion with confirmation
- Warning banner for production safety

## Keyboard Shortcuts

| Shortcut | Action |
|----------|--------|
| `⌘/Ctrl + K` | Open command palette |
| `⌘/Ctrl + D` | Go to Dashboard |
| `⌘/Ctrl + T` | Go to Tenants |
| `⌘/Ctrl + R` | Go to Routes |
| `⌘/Ctrl + M` | Go to Metrics |
| `Esc` | Close dialog/overlay |
| `?` | Show keyboard shortcuts help |

## Error Handling

The app includes comprehensive error handling:
- **User-friendly messages**: API errors are mapped to clear, actionable messages
- **Retry logic**: Automatic retry with exponential backoff for transient failures
- **Toast notifications**: Non-blocking feedback for errors and success states
- **Error boundary**: Graceful error recovery with retry options

## API Endpoints

### Auth
- `POST /api/auth/login` - Login (tenant or super-admin)
- `POST /api/auth/logout` - Logout
- `GET /api/auth/session` - Get current session

### Tenants
- `GET /api/tenants` - List tenants
- `POST /api/tenants` - Create tenant
- `GET /api/tenants/:id` - Get tenant details
- `PUT /api/tenants/:id` - Update tenant
- `DELETE /api/tenants/:id` - Delete tenant (cascade)

### Domains
- `GET /api/domains` - List domains
- `POST /api/domains` - Register domain
- `POST /api/domains/:domain/verify` - Initiate DNS verification
- `GET /api/domains/:domain/verify/status` - Check verification

### Routes
- `GET /api/tenants/:id/routes` - List routes
- `POST /api/tenants/:id/routes` - Create route
- `PUT /api/tenants/:id/routes/:rid` - Update route
- `DELETE /api/tenants/:id/routes/:rid` - Delete route

### Config & Quota
- `GET /api/tenants/:id/config` - Get config overrides
- `PUT /api/tenants/:id/config` - Update config
- `GET /api/tenants/:id/quota` - Get quotas
- `PUT /api/tenants/:id/quota` - Update quotas

### API Keys
- `GET /api/tenants/:id/apikeys` - List API keys
- `POST /api/tenants/:id/apikeys` - Create API key (returns key once)
- `DELETE /api/tenants/:id/apikeys/:kid` - Revoke API key

### Metrics
- `GET /api/tenants/:id/metrics/summary` - Metrics summary (totals, rates, deltas)
- `GET /api/tenants/:id/metrics/timeseries` - Time-series data (requests, latency)
- `GET /api/tenants/:id/metrics/routes` - Per-route metrics
- `GET /api/tenants/:id/metrics/errors` - Recent errors with details

### Raw Key Access (Super-Admin Only)
- `GET /api/raw/keys?pattern=*` - Scan for keys matching pattern
- `GET /api/raw/key/:key` - Get key value (auto-detects type)
- `PUT /api/raw/key/:key` - Set key value
- `DELETE /api/raw/key/:key` - Delete key
- `POST /api/raw/command` - Execute raw Redis command

## License

First-party FrontHouse code by Rob Linton is available under the [MIT licence](../LICENSE).
