# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project overview

RestaurantApp is an early-stage restaurant ordering app with two parts:

- `backend/`: ASP.NET Core Web API (.NET 10, controllers + OpenAPI) using EF Core with SQL Server. `Program.cs` sets up a CORS policy named `AllowAngularApp` that only allows the origins in `Cors:AllowedOrigins` (dev: `http://localhost:4200` and `http://127.0.0.1:4200` in `appsettings.Development.json`); the API refuses to start without one, so set `Cors__AllowedOrigins__0=https://<frontend host>` in production.
- `frontend/`: Angular 22 app (standalone components, signals, built-in `@if`/`@for` control flow, SSR via `@angular/ssr`; needs Node 22.22.3+ or 24.15+), styled with Bootstrap 5 + Bootstrap Icons (loaded through `angular.json` `styles`; no Bootstrap JS). Prices are in naira: `app.config.ts` sets `LOCALE_ID` `en-NG` and `DEFAULT_CURRENCY_CODE` `NGN`, so the `currency` pipe shows ₦. Brand colours are CSS variables in `src/styles.css` (`--brand`/`--brand-dark`/`--brand-soft` red-orange, `--accent` yellow, `--pink`, `--night` deep plum for the navbar/footer/hero, plus `--gradient-hot`/`--gradient-sun`), with DM Sans for body text and Bricolage Grotesque for headings (Google Fonts, linked in `index.html`); `.btn-primary` is a gradient with a glow, and animations are switched off under `prefers-reduced-motion`; Bootstrap button variants are re-themed there because they don't read `--bs-primary`. Customer pages under `components/customer/` (`/menu`, `/cart`, `/checkout`, `/order/:orderRef`), the cashier page under `components/cashier/` (`/cashier`), the menu-management page under `components/admin/` (`/admin`, add/edit/delete products and categories), the sales-report page `components/admin/reports/` (`/admin/reports`) and the staff login page under `components/auth/` (`/login`). The menu, cart, checkout and cashier pages render presentational components (`customer/product-card`, `cart-line`, `order-summary`, `checkout-form`; `cashier/order-card`, `status-badge`) that take `input()`s, emit `output()`s, use `OnPush` and inject no services: the pages own the data and API calls. Angular 22 made OnPush the default, so the components that relied on the old default (the pages, `AppComponent`, `DemoPayComponent` and two spec hosts) say `changeDetection: ChangeDetectionStrategy.Eager` explicitly; give every new component an explicit strategy. Likewise `withXhr()` keeps the demo build, the stories' demo API and the specs on the XHR backend now that `fetch` is the default (the app itself already used `withFetch()`), and `withNoIncrementalHydration()` keeps hydration as it was. `server.ts` doesn't trust `X-Forwarded-*` headers (no reverse proxy in front of it); add `trustProxyHeaders` to `AngularNodeAppEngine` only behind a proxy that sets them. Each component's CSS lives with it (component styles are scoped), so keep its markup and styles together. Customers never log in; `/cashier` and `/admin` require a staff login (see **Staff auth** below).

Controllers under `Controllers/` (`CategoriesController`, `ProductsController`, `OrdersController`, `PaymentsController`, `AuthController`) use `AppDbContext` directly (no service layer); request bodies are DTOs in `Dtos/`, responses are EF entities. Backend tests (xUnit v3) are in `backend.Tests/` (see **Backend tests** below); the frontend has Playwright e2e tests in `frontend/tests/`.

## Commands

### Backend (run from `backend/`)

```bash
dotnet build
dotnet run                        # http://localhost:5044 (default "http" profile)
dotnet run --launch-profile https # https://localhost:7096 + http://localhost:5044
```

Ports: the API is always `http://localhost:5044` in development (both profiles); `https://localhost:7096` is only added by the `https` profile. `UseHttpsRedirection` runs only outside Development, so the frontend should call `http://localhost:5044` (the Angular dev server runs on `http://localhost:4200`, which is an allowed CORS origin in Development). Only one instance can run at a time — a running `dotnet run`/`backend.exe` holds port 5044 and locks `bin/`, which makes `dotnet build` and `dotnet ef` fail; stop it first.

#### Backend tests (run from `backend.Tests/`)

```bash
dotnet test                                           # all tests
dotnet test --filter-class backend.Tests.OrdersTests  # one class
dotnet test --filter-method "*Webhook*"               # by method name
```

`ApiFactory` (`Infrastructure/ApiFactory.cs`) is a `WebApplicationFactory<Program>` that runs the real API in memory in the Development environment (JWT key, CORS, staff accounts from `appsettings.Development.json`) against `RestaurantDb_Tests` (override with `TEST_CONNECTION_STRING`). It **deletes and recreates that database from the migrations once per run**, and refuses to start unless the database name ends in `_Tests`. Paystack is replaced at the HTTP level by `FakePaystack` (set what verify reports with `SetTransaction`, read initialize bodies from `Initialized`); the secret key is `ApiFactory.PaystackSecretKey`. All test classes share one factory through `[Collection(ApiCollection.Name)]`, so they run one at a time. Tests never assume an empty database: create your own data with `TestData` helpers (`AddProductAsync`, `AddOrderAsync` for reports with a chosen date, `PlaceOrderAsync` through the API), and give report tests their own dates (they use days in 2001). `CreateClientAsAsync(Roles.Admin | Roles.Cashier)` returns a signed-in client. `dotnet test` runs on Microsoft.Testing.Platform, switched on in the root `global.json` (the .NET 10 SDK no longer runs xUnit v3 through VSTest). The tests don't use port 5044, so they work while the API is running, but `dotnet build` still fails if a running `backend.exe` locks `backend/bin/`. CI: `.github/workflows/backend-tests.yml` (push/PR to `main` touching `backend/`, `backend.Tests/` or `global.json`) runs them against a SQL Server service container.

In Development, the OpenAPI document is served at `/openapi/v1.json` (no Swagger UI is configured). `backend.http` holds sample requests for the VS/VS Code REST client.

#### EF Core migrations

```bash
dotnet ef migrations add <Name>
dotnet ef database update
```

#### Paystack keys

Online payment needs `Paystack:SecretKey` (and `Paystack:CallbackUrl`, set for dev in `appsettings.Development.json`); without them it's switched off and checkout's "Pay now" returns 503. Never commit the secret key. In development keep it in user secrets (the project has a `UserSecretsId`): `dotnet user-secrets set "Paystack:SecretKey" "sk_test_..."`; elsewhere set `Paystack__SecretKey`. To receive webhooks locally, expose the API with a tunnel and set `https://<tunnel>/api/payments/webhook` in the Paystack dashboard.

`dotnet ef database update` also seeds a sample menu (priced in naira) (`Data/SeedData.cs`, registered with `UseSeeding`/`UseAsyncSeeding` in `Program.cs`) — only when the `Categories` table is empty, so it never touches an existing menu. It also creates staff logins from the `StaffAccounts` config section (dev: `admin` / `Admin123!` and `cashier` / `Cashier123!` in `appsettings.Development.json`), only when the `Users` table is empty, so changing `StaffAccounts` later doesn't update existing accounts.

### Frontend (run from `frontend/`)

**Lock file and npm versions:** CI and the Docker image install with `npm ci` using the npm that ships with Node 22 (npm 10), which rejects a `package-lock.json` written by npm 11 when optional peer dependencies differ ("Missing: … from lock file"). After changing dependencies with a newer npm (including through `ng update`), rewrite the lock with `npx -y npm@10 install --package-lock-only --ignore-scripts` and check `npx -y npm@10 ci --dry-run` passes.

```bash
npm install
npm start                          # ng serve → http://localhost:4200
npm run build                      # production build (SSR) → dist/frontend
npm test                           # Karma + Jasmine (needs Chrome); add -- --watch=false --browsers=ChromeHeadless for a single headless run
npx ng test --include src/app/app.component.spec.ts   # single spec file
npm run serve:ssr:frontend         # serve SSR build → http://localhost:4000 (or $PORT)
npm run e2e                        # Playwright e2e tests in tests/ (Chromium); add -- tests/checkout.spec.ts or -g "<name>" to narrow
npx playwright show-report         # open the HTML report from the last run
npm run storybook                  # Storybook dev server → http://localhost:6006
npm run build-storybook            # static Storybook → storybook-static/
npm run test-storybook             # Storybook interaction tests, headless (after build-storybook)
npm run chromatic                  # publish to Chromatic (needs CHROMATIC_PROJECT_TOKEN in the environment)
```

Playwright (`playwright.config.ts`) starts the API, `ng serve` and a fake Paystack (`tests/fake-paystack.mjs`, port 5055); it reuses an already-running `ng serve` or fake Paystack, but **never an already-running API** (stop yours first, or the run fails because port 5044 is taken). The tests create real orders, so the API runs against a separate test database: the webServer command runs `dotnet ef database update` and then `dotnet run` with `ConnectionStrings__DefaultConnection` set to `E2E_CONNECTION_STRING` (default `RestaurantDb_E2E` on the local SQL Server, Windows auth), and with `Paystack__BaseUrl`/`Paystack__SecretKey` pointing at the fake. `usesFakePaystack()` in `tests/helpers.ts` still makes the online-payment tests in `payments.spec.ts` skip themselves if the API isn't using the fake. Pages are server-rendered, so open them with `gotoApp()` from `tests/helpers.ts`, which waits for hydration; clicks made before hydration do nothing. Staff pages need a login: `loginAs(page, request, 'admin' | 'cashier')` from `tests/helpers.ts` gets a token from the API and stores the session in `sessionStorage` before the page opens (the `STAFF` credentials there match the dev seed). Local runs use 2 workers, because more than that overloads the dev SSR server and `page.goto` times out.

CI (`.github/workflows/playwright.yml` at the repo root, on push/PR to `main`) runs the same suite against a SQL Server service container. It sets `E2E_CONNECTION_STRING` (SQL auth) and `ASPNETCORE_ENVIRONMENT=Development` (for the JWT key and staff accounts); Playwright creates and seeds the database as it does locally. CI uses 1 worker with 2 retries.

**Storybook** (10, `@storybook/angular`, config in `.storybook/`) runs through the `storybook`/`build-storybook` targets in `angular.json`, which build from `frontend:build:development` (same global styles) with `.storybook/tsconfig.json`, so `*.stories.ts` files are never part of the app builds. Both targets set `sourceMap: false`: since Angular 20 the development build's source maps clash with the ones Storybook makes itself, and webpack fails with "Multiple assets emit different content to the same filename … .map". Storybook still emits its own source maps. `.storybook/preview.ts` provides the naira locale (`provideNairaLocale()` in `src/testing/naira-locale.ts`, also used by unit tests), and `preview-head.html` loads the app's Google Fonts. Stories sit next to their components. Page stories (menu, cart, cashier) use `provideDemoApi()` and `setUpDemoPage()` from `src/stories/demo-api.ts`: the real pages against the demo build's in-browser API, starting from `demoDb()` (`src/stories/demo-fixtures.ts`), which is the demo data built for the fixed local date `DEMO_NOW`, with photos served from `src/demo/images` (`staticDirs`). Keep stories deterministic: no `new Date()`, randomness or network calls. **Declare every component output in the meta's `argTypes` as `{ action: '<name>' }`**: without Compodoc, the Angular renderer drops function args that have no action or control, so `fn()` spies would never be bound and play functions would see no calls. CSS animations start at `opacity: 0`, so in play functions check that fields exist (`toBeInTheDocument`) or `waitFor` visibility. `npm run test-storybook` (`scripts/test-storybook.mjs`) serves `storybook-static/` with Node's `http` module and runs `@storybook/test-runner`, which reuses the e2e tests' Playwright.

`.github/workflows/chromatic.yml` (push/PR to `main` touching `frontend/`) has two jobs: `interaction-tests` (build Storybook, run the play functions) and `chromatic` (`chromaui/action` with `CHROMATIC_PROJECT_TOKEN`, TurboSnap via `onlyChanged` and `fetch-depth: 0`, `exitZeroOnChanges`, `autoAcceptChanges: main`). The Chromatic job skips itself, with a notice, when the secret isn't available.

`.github/workflows/pages.yml` (on push to `main` touching `frontend/`, or run by hand) builds `npm run build:demo` and publishes `restaurant-demo.html` as `index.html` on GitHub Pages: https://ola20sarumi.github.io/RestaurantApp/ (repo Settings → Pages → Source must be "GitHub Actions").

`src/main.server.ts` must pass the `BootstrapContext` through to `bootstrapApplication` (required since Angular 19.2.x patch releases); without it the build fails during route extraction with `NG0401: Missing Platform`. Likewise, SSR only renders for hosts listed in `angular.json` → `build.options.security.allowedHosts` (currently `localhost`, `127.0.0.1`); other hosts silently fall back to client-side rendering — add the production hostname there when deploying.

### Docker (run from the repo root)

```bash
docker compose up --build          # site → http://localhost:4200, API → http://localhost:5044
docker compose down -v             # stop and delete the database volume
```

`docker-compose.yml` runs SQL Server 2025 (`db`; `MSSQL_PID` defaults to `Express`, because without it the image runs the Developer edition, which can't be used in production), a one-off `migrate` service, the API (`api`, container port 8080) and the SSR site (`web`, container port 4000, published on 4200 because that's the origin the Development CORS settings allow). `migrate` runs the EF Core migration bundle built into the API image (`backend/Dockerfile` → `/app/efbundle`), which also seeds the sample menu and staff logins. Compose uses `ASPNETCORE_ENVIRONMENT=Development` (dev JWT key, dev logins), so it's for local use only; the SA password defaults to a dev value and can be overridden with `MSSQL_SA_PASSWORD`. Inside the `web` container `localhost:5044` is the container itself, so the SSR server sends API calls to `API_INTERNAL_URL` (`http://api:8080/api`) instead: `serverApiInterceptor` (`services/server-api.interceptor.ts`) rewrites URLs on the server only, and the browser still uses `API_BASE_URL`.

### Frontend ↔ API

- The API base URL is the single constant `API_BASE_URL` in `frontend/src/app/api.config.ts` (`http://localhost:5044/api`).
- HTTP calls live in `src/app/services/`: `ProductService` (products, categories, including the admin create/update/delete calls) and `OrderService` (list/get/create orders, update status). Components inject these, never `HttpClient` directly; `models/restaurant.models.ts` mirrors the backend entities as camelCase JSON (back-references are `null` due to `IgnoreCycles`). Keep it in sync when changing `backend/Models`.
- Don't redirect from a page based on cart contents in `ngOnInit`: on the server the cart is always empty (no `localStorage`), so SSR would redirect every request. Show an empty state instead.
- `CartService` holds the cart in signals shared across pages and persists it to `localStorage` only in the browser (guarded with `isPlatformBrowser`, since pages are server-rendered).
- `POST /api/orders` takes a `CreateOrderRequest` (`backend/Dtos`): `fulfillmentType` (`DineIn`|`Takeout`|`Delivery`) plus customer details that depend on it — `customerName` is required for every type; `Takeout` and `Delivery` also need `customerPhone` (stored as an empty string for `DineIn`), and `Delivery` also needs `deliveryAddress` (enforced in `IValidatableObject.Validate`; the checkout page mirrors this by only rendering the fields the chosen type needs, using `FULFILLMENT_OPTIONS` from the frontend models) plus `{ productId, quantity }` items only; the server looks up prices and computes `TotalAmount`. Model-validation failures come back as a problem-details `errors` object, which the checkout page flattens into one message. Never post the `Order` entity itself — its required navigation properties make model validation fail with 400. Order statuses are restricted to `Pending, Preparing, Ready, Completed, Cancelled` (`AllowedStatuses` in `OrdersController`, mirrored by `ORDER_STATUSES` in the frontend models).
- Menu admin endpoints: `POST`/`PUT /api/categories[/{id}]` take a `CategoryRequest` and `POST`/`PUT /api/products[/{id}]` take a `ProductRequest` (`backend/Dtos/MenuRequests.cs`). `GET /api/products` returns available products only unless `?includeUnavailable=true` (the admin page; admins only, others get 403). `DELETE` returns 409 for a category that still has products or a product that appears in past orders — the FKs cascade, so deleting them would wipe order history; mark products unavailable instead. `describeApiError()` (`services/api-error.ts`) turns these and validation errors into one message.
- **Error responses must be JSON problem details**: return `Problem(detail: "...", statusCode: StatusCodes.Status409Conflict)` (or 400/401), never `Conflict("...")`/`BadRequest("...")` with a string. With `withFetch()`, Angular fails to parse a plain-text error body and drops it (`err.error` becomes a `SyntaxError`), so the user would only see the generic fallback. `describeApiError()` reads `errors` (validation) and then `detail`.
- `GET /api/orders/report?from=yyyy-MM-dd&to=yyyy-MM-dd&timeZone=<IANA id>` (admins; `OrderReport` in `backend/Dtos/OrderReport.cs`) returns totals, a per-order-type breakdown, one row per day and products sold for **finished** orders (`Completed`/`Cancelled`) placed in that range. Revenue, items sold and products count `Completed` orders only. Dates are calendar days in `timeZone` (the frontend sends the browser's), converted to UTC because `OrderDate` is stored as UTC. The range can be at most 366 days, and it defaults to today. Orders are counted on the day they were placed (there is no completed-at timestamp).
- **Payments (Paystack)**: `CreateOrderRequest.paymentMethod` is `Online` (Paystack) or `Counter` (cash/POS in person); `Online` needs `customerEmail` or `customerPhone` (checkout's "Pay with your Email / Phone number" toggle; eat-in only stores a phone when paying online by phone), and `Delivery` must be `Online`. Paystack requires an email, so a phone-only payer is sent to Paystack as `<phone digits>@<Paystack:PhoneOnlyEmailDomain>` (default `example.com`, so no receipt arrives; set it to a domain the restaurant owns). Every order gets an unguessable `Reference` (32 hex characters) used by the customer's page `/order/:orderRef`, never the sequential id. For an online order, checkout calls `POST /api/payments/{reference}/initialize`, which starts a Paystack transaction (amount in kobo, worked out on the server; callback URL from config) and returns `authorizationUrl`. The browser then goes to Paystack, and Paystack sends it back to `/order/{reference}?trxref=…`. That page calls `POST /api/payments/{reference}/verify`, which asks Paystack and returns an `OrderTracking` (no phone, email or address). `POST /api/payments/webhook` checks the `x-paystack-signature` HMAC-SHA512. An order becomes `Paid` only when Paystack confirms a successful transaction for exactly its total and currency (`TryMarkPaid`, idempotent). Transaction references are `{order reference}-{timestamp}`, one per attempt, because Paystack rejects reused references. `GET /api/orders` hides online orders until they're paid. Cashiers mark counter orders paid with `POST /api/orders/{id}/mark-paid`. The cart is kept until an online payment is confirmed, so a customer who cancels on Paystack can retry.
- `HttpClient` is registered with `withFetch()` in `app.config.ts`. Routes use `RenderMode.Server` (`app.routes.server.ts`), not prerendering, so `ng build` never calls the API and pages render live data; the server fetches the data and hydration's HTTP transfer cache stops the browser from re-requesting it. The exceptions are `/admin`, `/admin/reports`, `/cashier` and `/login`, which use `RenderMode.Client` (see **Staff auth**), and `/order/:orderRef`, which posts to the verify endpoint and may empty the browser's cart.

### Staff auth

- **Backend**: `POST /api/auth/login` (`AuthController`, `LoginRequest`/`LoginResponse` in `Dtos/AuthDtos.cs`) checks the password against `User.PasswordHash` (ASP.NET Core `PasswordHasher<User>`) and returns `{ token, username, role, expiresAt }`. The token is an HS256 JWT signed with `Jwt:Key`, holding the user's role as a claim. A wrong username and a wrong password both get the same 401 message. JWT settings bind to `JwtOptions` (`Auth/JwtOptions.cs`, the `Jwt` config section). `Program.cs` refuses to start if `Jwt:Key` is shorter than 32 bytes. The dev key is in `appsettings.Development.json`; anywhere else, set `Jwt__Key` through the environment or a secret store.
- **Roles** are the constants in `Models/User.cs`: `Roles.Admin`, `Roles.Cashier`, and `Roles.Staff` (both, for `[Authorize(Roles = Roles.Staff)]`). Admins can do everything a cashier can.
- **Protected endpoints**: menu create/update/delete and `?includeUnavailable=true` need `Admin`. `GET /api/orders`, `GET /api/orders/{id}` and `PUT /api/orders/{id}/status` need `Staff`, because orders hold customer contact details. Reading the menu and `POST /api/orders` (customer checkout) stay anonymous. Add `[Authorize(Roles = ...)]` to any new staff-only endpoint.
- **Frontend**: `AuthService` keeps the session (`StaffSession`) in a signal and saves it to `sessionStorage` in the browser only, so each tab has its own sign-in and signing out in one tab never affects staff signed in elsewhere (closing the tab signs out). An expired token counts as signed out. `authInterceptor` (registered in `app.config.ts`) adds `Authorization: Bearer <token>` to API calls (but not to `/auth/*`), and on a 401 it signs the user out and sends them to `/login`. `staffGuard` checks `route.data.roles` in `app.routes.ts`, and if the check fails it redirects to `/login?returnUrl=…`. `LoginComponent` gets `returnUrl` as an input (`withComponentInputBinding()`), only follows in-app paths, and with no `returnUrl` it goes to `AuthService.homePage()` (`/admin` for admins, `/cashier` for cashiers). The navbar shows Admin/Cashier/Sign out links based on the role (below 992px they fold into a "Staff menu" button, toggled by the `staffMenuOpen` signal in `AppComponent` with Bootstrap's collapse CSS, and closed on navigation, a click inside it or Escape); customers see no staff links there, only a discreet "Staff login" link in the footer (hidden once signed in).
- **SSR**: the session exists only in browser `sessionStorage`, so the server can't run the guard or fetch staff data. That's why `/admin`, `/cashier` and `/login` render client-side (`RenderMode.Client`). Any new staff page needs the same entry in `app.routes.server.ts`.

## Architecture

- **Database**: SQL Server 2025 (Docker and CI run the `2025-latest` image as Express; 2025 is needed for the vector search planned in Phase 9) via `ConnectionStrings:DefaultConnection` in `appsettings.json` — `Server=localhost;Database=RestaurantDb;Trusted_Connection=True` (Windows auth, local default instance).
- **`Data/AppDbContext.cs`**: single DbContext exposing `Categories`, `Products`, `Orders`, `OrderItems`, `Users` (`Username` unique, max 50 characters). All money columns (`Product.Price`, `Order.TotalAmount`, `OrderItem.UnitPrice`) are configured to `decimal(18,2)` here — add the same precision config for any new decimal properties.
- **Domain model** (`Models/`, convention-based EF mapping, no data annotations):
  - `Category` 1→many `Product`
  - `Order` 1→many `OrderItem` (navigation named `Items`)
  - `OrderItem` → `Product`; `UnitPrice` is stored on the item (snapshot of price at order time)
  - `Order.Status` is a free-form string defaulting to `"Pending"`; payment is tracked separately in `PaymentMethod` (`PaymentMethods.Online`/`Counter`), `PaymentStatus` (`PaymentStatuses.Unpaid`/`Paid`), `PaidAt` and `PaystackReference` (constants in `Models/Order.cs`). The `AddOrderPayments` migration gave existing orders references and marked completed ones paid
  - `User` (staff only: `Username`, `PasswordHash`, `Role` = `"Admin"` | `"Cashier"`) has no relationships, and its table was added by the `AddStaffUsers` migration
- Navigation properties form cycles (`Category.Products` ↔ `Product.Category`, `Order.Items` ↔ `OrderItem.Order`). `Program.cs` sets `ReferenceHandler.IgnoreCycles`, so back-references serialize as `null` instead of throwing.
- Migrations live in `Migrations/` (namespace `backend.Migrations`); root namespace is `backend`.

## Repository note

`RestaurantApp/` is its own git repository (branch `main`).
