This is a [Next.js](https://nextjs.org) project bootstrapped with [`create-next-app`](https://nextjs.org/docs/app/api-reference/cli/create-next-app).

## Getting Started

First, run the development server:

```bash
npm run dev
# or
yarn dev
# or
pnpm dev
# or
bun dev
```

Open [http://localhost:3000](http://localhost:3000) with your browser to see the result.

`API_BASE_URL` (server-only, default `http://localhost:7000`) is the API gateway that `lib/api.ts` calls.

`TRUST_PROXY_HEADERS=true` forwards the visitor's address to the gateway (the rightmost `X-Forwarded-For` entry), so
rate limits and sign-in throttling apply per visitor rather than to the whole app. Set it only when a reverse proxy in
front of Next sets `X-Forwarded-For` and Next cannot be reached around it: without such a proxy, a browser could send
its own header and choose its bucket. Unset, every visitor shares the Next server's address.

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

You can start editing the page by modifying `app/page.tsx`. The page auto-updates as you edit the file.

This project uses [`next/font`](https://nextjs.org/docs/app/building-your-application/optimizing/fonts) to automatically optimize and load [Geist](https://vercel.com/font), a new font family for Vercel.

## Learn More

To learn more about Next.js, take a look at the following resources:

- [Next.js Documentation](https://nextjs.org/docs) - learn about Next.js features and API.
- [Learn Next.js](https://nextjs.org/learn) - an interactive Next.js tutorial.

You can check out [the Next.js GitHub repository](https://github.com/vercel/next.js) - your feedback and contributions are welcome!

## Deploy on Vercel

The easiest way to deploy your Next.js app is to use the [Vercel Platform](https://vercel.com/new?utm_medium=default-template&filter=next.js&utm_source=create-next-app&utm_campaign=create-next-app-readme) from the creators of Next.js.

Check out our [Next.js deployment documentation](https://nextjs.org/docs/app/building-your-application/deploying) for more details.
