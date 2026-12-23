import { NextRequest, NextResponse } from "next/server";
import { ACCESS_COOKIE, REFRESH_COOKIE, setAuthCookies } from "@/lib/authCookies";
import { refreshTokens, type RefreshResult } from "@/lib/tokenRefresh";

// Every page shows who is signed in (the navbar at least), and a render cannot store cookies, so an expired session is
// refreshed here, before the page renders. Without it a shopper would look signed out once the access token expires.

// Refresh a little before expiry; the API allows no clock skew.
const REFRESH_MARGIN_MS = 30_000
// How long a page waits for the refresh. Past it the page renders without a session; the exchange itself goes on, and
// the visitor's next request gets its result.
const REFRESH_WAIT_MS = 5_000

/** Pages that are nothing without a session: a visitor goes to sign-in. Every other page renders for a visitor too. */
const SIGNED_IN_ONLY = ["/account", "/orders", "/adminPanel"]

// JWT segments are base64url, which plain atob rejects ('-', '_', no padding).
function expiresAt(token: string): number | null {
    try {
        const segment = token.split(".")[1]
        const base64 = segment.replace(/-/g, "+").replace(/_/g, "/")
        const payload = JSON.parse(atob(base64.padEnd(Math.ceil(base64.length / 4) * 4, "=")))
        return typeof payload.exp === "number" ? payload.exp * 1000 : null
    }
    catch {
        return null
    }
}

function expiresWithin(token: string, ms: number): boolean {
    const exp = expiresAt(token)
    return exp === null || Date.now() + ms >= exp
}

function needsSession(pathname: string): boolean {
    return SIGNED_IN_ONLY.some((path) => pathname === path || pathname.startsWith(`${path}/`))
}

// The cookies are left alone, here and wherever a refresh is refused. A refusal can also mean that a parallel request
// was first to use this token (see lib/tokenRefresh.ts); deleting the cookies would then throw away the new ones that
// request has just stored, and sign the shopper out. A token that really is dead does no harm: it is refused again.
function continueSignedOut(req: NextRequest) {
    return needsSession(req.nextUrl.pathname)
        ? NextResponse.redirect(new URL("/autorization", req.url))
        : NextResponse.next()
}

function waitFor(refresh: Promise<RefreshResult>): Promise<RefreshResult> {
    let timer: ReturnType<typeof setTimeout>
    const timeout = new Promise<RefreshResult>((resolve) => {
        timer = setTimeout(() => resolve({ status: "unavailable" }), REFRESH_WAIT_MS)
    })
    return Promise.race([refresh, timeout]).finally(() => clearTimeout(timer))
}

export async function proxy(req: NextRequest) {
    const accessToken = req.cookies.get(ACCESS_COOKIE)?.value
    const refreshToken = req.cookies.get(REFRESH_COOKIE)?.value

    if (accessToken && !expiresWithin(accessToken, REFRESH_MARGIN_MS)) return NextResponse.next()

    // Valid for a few seconds more, which is enough for this page if there is nothing to refresh it with.
    const stillValid = accessToken !== undefined && !expiresWithin(accessToken, 0)
    if (!refreshToken) return stillValid ? NextResponse.next() : continueSignedOut(req)

    const refresh = await waitFor(refreshTokens(refreshToken, req.headers))

    if (refresh.status === "refused") return stillValid ? NextResponse.next() : continueSignedOut(req)
    // A rate limit or an outage must not sign the user out: the page renders without the session or shows its own error,
    // and the next request tries again.
    if (refresh.status === "unavailable") return NextResponse.next()

    // The new pair goes on the request, so cookies() sees it during this render, and on the response for the browser.
    req.cookies.set(ACCESS_COOKIE, refresh.tokens.accessToken)
    req.cookies.set(REFRESH_COOKIE, refresh.tokens.refreshToken)
    const response = NextResponse.next({ request: { headers: req.headers } })
    setAuthCookies(response.cookies, refresh.tokens)
    return response
}

export const config = {
    matcher: [
        {
            // Every page, and so every server action too: actions are posted to the page they are on, and call the API
            // with the same token. Not the route handlers, the build's assets and the files in public/.
            source: "/((?!api/|_next/|.*\\.(?:ico|svg|png|jpg|jpeg|webp|avif|txt|xml)$).*)",
            // Prefetches are skipped: they hold no page data, and every page checks the session itself.
            missing: [
                { type: "header", key: "next-router-prefetch" },
                { type: "header", key: "purpose", value: "prefetch" },
            ],
        },
    ],
};
