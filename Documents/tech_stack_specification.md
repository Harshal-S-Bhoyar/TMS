# Tech Stack Specification

## 1. Locked Tech Stack Overview

| Layer | Selected Technology | Role in System |
|---|---|---|
| **Frontend Framework** | React 19 + TypeScript (Vite + `@vitejs/plugin-basic-ssl`) | HTTPS dev SPA (`https://localhost:5173`) for Unified Task Hub, optimistic UI, and live sync |
| **Server State & Caching** | TanStack Query v5 (`@tanstack/react-query@5.108.9`) | API caching, optimistic status mutations, and auto-rollback |
| **Data Table** | TanStack Table v9 (`@tanstack/react-table@9.3.3`) | Headless filtering, sorting, and pagination |
| **UI Components & Styling** | Tailwind CSS v4 (`@tailwindcss/vite`) + Brand Kit tokens *(shadcn/ui primitives added in Phases 1–3)* | Brand Kit styling, accessible dropdowns, modals, badges, and clean table styling |
| **Real-Time Transport** | ASP.NET Core SignalR (In-Memory, `@microsoft/signalr@10.0.11`) | Live push updates scoped to `team-{teamId}` groups (matched to `.NET 10 LTS`) |
| **Backend Framework** | ASP.NET Core (.NET 10 LTS) REST API with Controllers | Structured `[ApiController]` endpoints with attribute routing, model binding, and `[Authorize]` policies |
| **Architecture Pattern** | Vertical Slice Architecture (VSA) | Feature-isolated controllers and handlers without MediatR bloat |
| **ORM / Data Access** | EF Core 10 (Direct `DbContext`) | Migrations, LINQ, Named Query Filters (`"Admin"`, `"SoftDelete"`), `RowVersion` |
| **Serialization & Enums** | `System.Text.Json` + `JsonStringEnumConverter` | Strings everywhere (`nvarchar(32)` in SQL Server, string JSON in REST & SignalR) |
| **Authentication** | Custom 9-col `User` + `AddCookie()` + `PasswordHasher<User>` + `ICurrentUser` | Lean user table (`MustChangePassword`, `SecurityStamp`) with instant revocation |
| **Database** | SQL Server (Developer / Express) | Relational storage, filtered unique indexes (`WHERE [Role] = 'TeamLead'`, `WHERE DeletedAt IS NULL`), native `rowversion` |

---

## 2. Detailed Justification

- **React 19 + TanStack Query/Table + SignalR (Over HTMX + SSE):** Optimistic status rollback and live updates without clobbering active filters require client cache state; SignalR provides built-in `team-{id}` groups and cookie auth.
- **ASP.NET Core (.NET 10 LTS) Controllers + VSA (Over Repository Pattern):** EF Core `DbContext` is already a Unit of Work and `DbSet<T>` is a Repository; thin `[ApiController]` classes delegating to feature-scoped handlers keep attribute routing, automatic `400 ProblemDetails` validation, and `[Authorize(Policy = "...")]` clean without MediatR/AutoMapper indirection.
- **Custom `User` + Cookie Auth + `ICurrentUser` (Over Full Identity & JWT):** Keeps only `PasswordHasher<User>` from `Identity.Core`, avoids 7 unused Identity tables, works natively with SignalR cookies, and supports instant `SecurityStamp` revocation.
- **String Enums Everywhere (Over Numeric Enums):** Storing enums as `nvarchar(32)` in SQL Server and serializing them as strings via `JsonStringEnumConverter` on both `AddControllers()` and `AddSignalR()` makes rows readable in SSMS and payloads readable in browser DevTools without lookup tables.
- **SQL Server (Single Server):** Native `rowversion`, filtered unique indexes (`WHERE [Role] = 'TeamLead'` and `WHERE DeletedAt IS NULL`), and free Express edition (10GB cap).

---

## 3. What to Avoid During Development
- **Avoid fat controllers:** Keep `[ApiController]` methods thin—delegate business logic and EF Core queries to the feature's VSA handler class.
- **Avoid numeric enums:** Register `JsonStringEnumConverter` on both `AddControllers()` and `AddSignalR()`, and map enums to `nvarchar(32)` in EF Core.
- **Avoid custom password hashing or cookie encryption:** Always use `PasswordHasher<User>` and `AddCookie()`.
- **Avoid adding MediatR, AutoMapper, or Redis prematurely.**
- **Avoid storing auth tokens in `localStorage`:** Stick strictly to HttpOnly cookies + Antiforgery tokens.
- **Avoid duplicating server state in Redux/Zustand:** Let TanStack Query own all server state.