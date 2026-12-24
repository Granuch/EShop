# EShop storefront and admin panel

A [Next.js](https://nextjs.org) application with two parts: the shop (`app/(shop)`) and the admin panel
(`app/adminPanel`). It is a client of the API gateway and has no data of its own. The API it builds on is described in
[docs/01-overview/frontend](../docs/01-overview/frontend/README.md).

## Getting Started

Start the backend first ([Docker Setup](../docs/02-getting-started/docker-setup.md)), then, with Node 24:

```bash
npm ci
npm run dev
```

Open [http://localhost:3000](http://localhost:3000). The admin panel is at `/adminPanel`, for an account that holds at
least one permission, such as the seeded administrator.

There are no automated tests. CI runs `npm run lint`, `npx next typegen` with `npx tsc --noEmit`, and `npm run build`.

`API_BASE_URL` (server-only, default `http://localhost:7000`) is the API gateway that `lib/api.ts` calls.

`TRUST_PROXY_HEADERS=true` forwards the visitor's address to the gateway (the rightmost `X-Forwarded-For` entry), so
rate limits and sign-in throttling apply per visitor rather than to the whole app. Set it only when a reverse proxy in
front of Next sets `X-Forwarded-For` and Next cannot be reached around it: without such a proxy, a browser could send
its own header and choose its bucket. Unset, every visitor shares the Next server's address.

`STRIPE_PUBLISHABLE_KEY` is handed to the payment page for Stripe.js. It must be from the same Stripe account as the
secret key of the Payment service.

### Sessions

Both tokens live in `httpOnly` cookies (`lib/authCookies.ts`), so the browser's scripts never see them and every API call
goes through this server. The access token lives 15 minutes. The refresh token lives 7 days, and every refresh issues a
new one with 7 days again, so a user has to sign in again only after 7 days without a visit.

- **`proxy.ts` refreshes an expired session before a page renders**, on every page, because a render cannot store cookies
  and every page shows who is signed in. Server actions are covered too: they are posted to the page they are on. Only
  `/account`, `/orders` and `/adminPanel` send a visitor to sign-in; every other page renders without a session.
- **Requests with the same refresh token share one refresh** (`lib/tokenRefresh.ts`). Identity accepts a refresh token
  once, so without this the second of two tabs would be signed out. The pair stays available for 60 seconds, for requests
  that left with the old cookies or whose first answer never arrived.
- **A refused refresh never deletes the cookies**, because a parallel request may have replaced them. An outage or a rate
  limit does not sign anyone out either.
- The proxy calls the gateway itself. It must not call its own address: behind a reverse proxy that ends TLS, that
  address is `https://` on a port that speaks plain HTTP.
- The shared state is in this process, so run one instance. With more, a request that reaches another instance at the
  same moment can render signed out once; the session itself survives.

### Permissions

The UI decides what to show by the `permissions` of the profile (`hasPermission` in `lib/admin/auth.ts`, the sections in
`lib/admin/permissions.ts`), never by the name of a role. The services make the decision again on every call. A refusal
with a body says why, and the form shows it; one without a body to a user who holds the permission means that the access
token is older than the change, and the page says how to get the new rights.

### The role editor

`/adminPanel/roles` creates roles and sets what they grant. Identity decides on every save; the page only avoids offering
what it would refuse:

- **Ticking a write ticks its read, and clearing a read clears its writes** (`withPermission` in
  `lib/admin/permissions.ts`), because Identity refuses a write without its read.
- **Boxes are locked** for permissions the operator does not hold. The whole role is locked, members included, when it
  grants more than they hold; `Admin` and `User` never change.
- **The boxes and the role's `version` always come from the same read.** If the stored set changes under an open page, the
  form starts over with the new one. Never send old ticks with a new version: that would undo someone else's change
  without the 409.
- **An operator who takes a permission away from their own role is asked first**, unless another role of theirs grants it
  too: they cannot give back what they no longer hold.

The permissions, the read rules and the texts beside the boxes are a copy in `lib/admin/permissions.ts`, because no
endpoint returns them. `AdminPanelPermissionsTests` (in the solution's BuildingBlocks unit tests) fails when the copy and
`EShopPermissions` differ.

## How it runs in production

`Dockerfile` builds the standalone Next.js server. CI publishes the image, and it runs in Kubernetes behind the ingress,
next to the services ([deploy/README.md](../deploy/README.md)). Only this server is public; the gateway is reachable
inside the cluster only.

Next.js 16 differs from earlier versions in ways that matter here. Its documentation for the installed version is in
`node_modules/next/dist/docs/`.
