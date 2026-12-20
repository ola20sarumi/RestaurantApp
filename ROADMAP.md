# RestaurantApp: project history and roadmap

Dec 14, 2026 · Gani · updated Dec 15, 2026

## Summary

RestaurantApp went from first commit to a tested, deployed, mobile-ready ordering system in 7 phases over 5 weeks (5 October to 9 November 2026), in 42 commits and 19 pull requests. The next two phases prepare the app for AI and then add AI features.

The app lets customers order to eat in, take out or have delivered, pay online with Paystack or at the till, and follow their order's status. Staff log in to work the cashier queue, manage the menu and read sales reports. It is built with ASP.NET Core (.NET 10), EF Core, SQL Server and Angular 22, with Claude Code as a coding assistant directed through CLAUDE.md.

Phases 1–7 group the commit history into delivered milestones. Phases 8–9 are the plan for the next stage. Each phase below lists its goal, what was delivered and how it was checked. [Repository](https://github.com/ola20sarumi/RestaurantApp) · [Live demo](https://ola20sarumi.github.io/RestaurantApp/)

## Timeline

Seven phases in five weeks, from first commit to mobile-ready (5 October to 9 November 2026):

```mermaid
gantt
    dateFormat YYYY-MM-DD
    axisFormat %d %b
    section Delivered
    1. Core ordering                     :done, p1, 2026-10-05, 1d
    2. Staff access, admin and tests     :done, p2, 2026-10-13, 2d
    3. Payments and security             :done, p3, 2026-10-14, 1d
    4. Documentation and demo            :done, p4, 2026-10-16, 1d
    5. Docker and visual design          :done, p5, 2026-10-28, 1d
    6. Test infrastructure and publishing :done, p6, 2026-11-02, 1d
    7. Mobile and responsive design      :done, p7, 2026-11-09, 1d
```

The work came in short bursts: most phases were built in a single day, with gaps of up to 12 days between them.

## Phases

### Phase 1: Core ordering (5 October)

**Goal:** a customer can order from a menu and the cashier can see it.

- ASP.NET Core API with EF Core models, a first migration and seed data
- Controllers for categories, products and orders
- Angular frontend: menu, cart, checkout and cashier dashboard
- Eat in, takeout and delivery, with customer details at checkout

**Result:** a working order flow end to end, run locally.

### Phase 2: Staff access, admin and tests (13–14 October)

**Goal:** protect staff pages, let staff run the menu, and test it automatically.

- Staff login with JWT, sessions kept per browser tab
- Menu admin page to add, edit and delete products and categories
- Sales reports page; errors returned as JSON problem details
- Playwright end-to-end tests, run in GitHub Actions on every push

**Result:** the first CI pipeline; every later change is checked by it.

### Phase 3: Payments and security (14 October)

**Goal:** take real payments safely.

- Online payment with Paystack and an order status page
- An order is marked paid only after Paystack confirms the amount and currency, by callback check or HMAC-signed webhook
- CORS limited to configured origins; template code removed

**Result:** the first work done through pull requests (#1, #2). Every change since has gone through a PR.

### Phase 4: Documentation and demo (16 October)

**Goal:** let someone understand and try the app without installing it.

- A self-contained demo build with an in-browser mock API
- README, MIT license and screenshots

**Result:** the project is presentable as a portfolio piece.

### Phase 5: Docker and visual design (28 October)

**Goal:** run everything with one command and give the app its own look.

- Docker images and `docker-compose.yml` for SQL Server, migrations, API and site, plus a CI job that runs them
- A bold, colourful theme with brand colours and fonts

**Result:** `docker compose up --build` starts the whole app.

### Phase 6: Test infrastructure and publishing (2 November)

**Goal:** make the tests reliable and put the demo online.

- End-to-end tests on a separate database, so test orders never touch real data
- Demo published to GitHub Pages on every push to `main`
- Storybook, interaction tests and Chromatic visual regression tests (#14)
- Cart, checkout and confirmation pages restyled; README and code comments corrected

**Result:** four kinds of automated checks: end-to-end, unit, interaction and visual.

### Phase 7: Mobile and responsive design (9 November)

**Goal:** the app works well on phones and tablets, down to 320 px wide.

- Fluid spacing and type, touch-sized buttons and fields
- Phone and tablet layouts for menu, cart, checkout, staff pages and the navbar
- Mobile and desktop layout tests in Playwright
- Cashier order cards colour-coded by status

**Result:** the app is usable on any screen size, with tests that keep it that way.

## Next phases

The next two phases keep the same way of working: one pull request per change, CI green before merging, and CLAUDE.md and the README updated at the end of each phase.

### Phase 8: Foundations

**Goal:** a supported, testable base for AI work.

**Status:** done. The backend tests, a security fix and the Angular upgrades (#21–#25), SQL Server 2025 (#27), the fake AI server and the AI threat model (#28, #29), the `IChatClient` model interface (#30), the AI config switch with its 503 fallback (#32) and the privacy rule. Next: Phase 9, starting with the ordering assistant.

- [x] Add a backend test project (xUnit): 61 tests through the real API against SQL Server, with a fake Paystack, run in CI on every backend change (#22)
- [x] Fix two high-severity .NET package advisories (`System.Security.Cryptography.Pkcs`, `Microsoft.Bcl.Cryptography`) by updating to .NET 10.0.16 packages (#21)
- [x] Upgrade Angular 19, which is out of support, to 22, one major version per PR (#23, #24, #25); Angular 22 needs Node 22.22.3+ or 24.15+
- [x] Upgrade SQL Server from 2022 to 2025, needed for vector search: Docker and both CI workflows use the `2025-latest` image
  - [x] Set the SQL Server edition explicitly in Docker: without `MSSQL_PID`, the image runs the Developer edition, which can't be used in production (Express is free and enough for one restaurant)
- [x] Add a fake AI server for Playwright, like the fake Paystack, and a threat model for AI risks based on the OWASP Top 10 for LLM applications
  - [x] Fake AI server (`tests/fake-ai.mjs`): OpenAI-compatible, as served by Ollama, with streaming, tool calls, scripted errors and delays, and a log of what it received
  - [x] Threat model: [docs/ai-threat-model.md](docs/ai-threat-model.md), based on the OWASP Top 10 for LLM Applications 2026, with ground rules, controls and tests for each risk, and a checklist for AI pull requests
- [x] Call models through one interface (`IChatClient` from Microsoft.Extensions.AI), so the model or provider can change without touching the features: an OpenAI-compatible client (Ollama, hosted providers, the fake AI server) configured by the `AI` section, with a timeout, no retries, one `AiUnavailableException` for every failure, and logs without text
- [x] AI is optional: each AI feature has a config switch, and when it's off or the model is unreachable the endpoint returns a 503 problem-details message and the rest of the app works as before, the same way Paystack does: `AI:Features:<Name>` switches, `[AiFeature]` on endpoints, every `AiUnavailableException` answered with 503, and `GET /api/ai/features` for the frontend
- [x] Privacy rule: customer names, phone numbers, emails and addresses are never sent to a model or written to AI logs: `AiOrderView` is the only form of an order a model may see, the `IChatClient` pipeline masks phone numbers and emails in customer messages, and AI logs hold no text

### Phase 9: AI features

**Goal:** add AI where it solves a real problem in the app.

Features ship one at a time, in the order below: each one is built, measured against its evals and merged before the next starts. The ordering assistant comes first because the others reuse its groundwork.

- Ordering assistant on a local model through Ollama, with tool calling and customer confirmation
  - The tools call the real API, so prices and totals always come from the server, never from the model
  - The model is chosen by eval results, since small local models vary a lot in how well they call tools
- RAG over dish descriptions and a restaurant FAQ, using SQL Server vectors
  - Compared in evals against putting the whole menu and FAQ in the prompt, with the reason for the choice written down (a menu this size fits in one prompt)
  - Embeddings refresh when a dish or the FAQ changes
- ML.NET sales forecast on the reports page, compared against a simple baseline
  - Forecasts need months of order history; until the data exists it runs on generated data and the page says so
- AI quality dashboard with evals in CI, and a read-only MCP server built with the official C# MCP SDK
  - Every PR runs fast, repeatable checks against the fake AI server; the full evals against a real model run on a schedule or by hand
  - The MCP server requires authentication, because sales data is private. Using C# keeps the project to two languages (C# and TypeScript) and lets the server reuse the backend's .NET tooling and CI
- For every AI feature:
  - Limits: a target response time, and rate limits on public endpoints so nobody can tie up the model
  - Monitoring: log tool calls, failures and customer confirmations (without personal data) to see how the features behave in use

- [x] Phase 8: Foundations
- [ ] Phase 9: AI features
