// One refresh per refresh token, however many requests ask for it.
//
// Identity rotates the refresh token on every use, so of two requests that arrive with the same expired session only the
// first can refresh it; the other would be told the token is dead. That happens all the time: a browser restores
// several tabs, a page and a server action go out together, a visitor reloads before the first answer came back. So
// requests with the same refresh token share one call, and for a short while after it they all get the pair it returned.
//
// The state is in this process. The ui runs as one replica (deploy/base/apps/ui.yaml); with more, requests with the
// same token could reach different ones. The loser is then refused, which is why a refusal never deletes the cookies
// (proxy.ts): the winner's answer has already replaced them, or is about to.

import { gatewayFetch } from "./api"

export type TokenPair = { accessToken: string; refreshToken: string; expiresIn: number }

export type RefreshResult =
    | { status: "refreshed"; tokens: TokenPair }
    /** Identity does not accept this refresh token: the visitor has to sign in again. */
    | { status: "refused" }
    /** A rate limit or an outage. The session may well be alive, so nobody is signed out for it. */
    | { status: "unavailable" }

type Entry = { result: Promise<RefreshResult>; settled: RefreshResult | null; expiresAt: number }

/** How long a request that still carries the old token gets the pair that replaced it. */
const SHARED_FOR_MS = 60_000
/** A refused token is remembered longer: it never becomes valid, and Identity allows 10 calls a minute per address. */
const REFUSED_FOR_MS = 10 * 60_000
/** Made-up tokens must not fill the memory. */
const MAX_ENTRIES = 10_000

// On globalThis, because Next bundles the proxy, the route handlers and the server actions separately and each bundle
// would otherwise get a map of its own.
const store = globalThis as typeof globalThis & { __eshopTokenRefreshes?: Map<string, Entry> }
const entries = (store.__eshopTokenRefreshes ??= new Map<string, Entry>())

function find(refreshToken: string): Entry | undefined {
    const entry = entries.get(refreshToken)
    if (entry && entry.expiresAt <= Date.now()) {
        entries.delete(refreshToken)
        return undefined
    }
    return entry
}

function makeRoom() {
    const now = Date.now()
    for (const [token, entry] of entries) if (entry.expiresAt <= now) entries.delete(token)
    // Oldest first (a Map keeps insertion order), and never a call that is still running.
    for (const [token, entry] of entries) {
        if (entries.size < MAX_ENTRIES) break
        if (entry.settled) entries.delete(token)
    }
}

async function requestTokens(refreshToken: string, visitor: Headers): Promise<RefreshResult> {
    try {
        const res = await gatewayFetch("/api/v1/auth/refresh-token", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({ refreshToken }),
        }, visitor)
        // 401 is a dead token, 400 an empty or malformed one.
        if (res.status === 400 || res.status === 401) return { status: "refused" }
        if (!res.ok) return { status: "unavailable" }
        const data = await res.json() as TokenPair
        return {
            status: "refreshed",
            tokens: { accessToken: data.accessToken, refreshToken: data.refreshToken, expiresIn: data.expiresIn },
        }
    }
    catch {
        return { status: "unavailable" }
    }
}

function exchange(refreshToken: string, visitor: Headers): Promise<RefreshResult> {
    const known = find(refreshToken)
    if (known) return known.result

    if (entries.size >= MAX_ENTRIES) makeRoom()
    const entry: Entry = { result: requestTokens(refreshToken, visitor), settled: null, expiresAt: Infinity }
    entries.set(refreshToken, entry)
    // Nothing cancels the call: it finishes even if the visitor has left, so a pair that Identity has already issued is
    // still here for their next request.
    void entry.result.then((result) => {
        entry.settled = result
        if (entries.get(refreshToken) !== entry) return
        // An outage is not remembered: the next request tries again.
        if (result.status === "unavailable") entries.delete(refreshToken)
        else entry.expiresAt = Date.now() + (result.status === "refused" ? REFUSED_FOR_MS : SHARED_FOR_MS)
    })
    return entry.result
}

/**
 * Exchanges the refresh token for a new pair, or returns the pair another request has just exchanged it for (the
 * newest one, if that pair was exchanged again since). `visitor` is the incoming request's headers.
 */
export async function refreshTokens(refreshToken: string, visitor: Headers): Promise<RefreshResult> {
    let result = await exchange(refreshToken, visitor)
    while (result.status === "refreshed") {
        const newer = await find(result.tokens.refreshToken)?.result
        if (!newer || newer.status === "unavailable") break
        result = newer
    }
    return result
}

/** The newest refresh token this one was exchanged for, or itself. For sign-out and for a refresh that must be new. */
export async function currentRefreshToken(refreshToken: string): Promise<string> {
    let current = refreshToken
    for (let entry = find(current); entry; entry = find(current)) {
        const result = await entry.result
        if (result.status !== "refreshed") break
        current = result.tokens.refreshToken
    }
    return current
}

/** After a sign-out no late request may be handed a pair again. */
export function forgetRefreshes(refreshToken: string) {
    let token: string | null = refreshToken
    while (token) {
        const settled: RefreshResult | null = entries.get(token)?.settled ?? null
        const refused: RefreshResult = { status: "refused" }
        entries.set(token, { result: Promise.resolve(refused), settled: refused, expiresAt: Date.now() + REFUSED_FOR_MS })
        token = settled?.status === "refreshed" ? settled.tokens.refreshToken : null
    }
}
