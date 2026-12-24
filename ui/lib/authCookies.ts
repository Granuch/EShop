// Both tokens live in httpOnly cookies, so the browser never sees them and every API call goes through this server.
// `secure` is always on: browsers exempt only localhost, so any other host must be served over HTTPS.
export const ACCESS_COOKIE = "access_token"
export const REFRESH_COOKIE = "refresh_token"

const base = { httpOnly: true, secure: true, sameSite: "lax" as const, path: "/" }

type CookieJar = { set(name: string, value: string, options: typeof base & { maxAge: number }): unknown }

/** Stores a token pair, on a response's cookies or on cookies() inside a server action. */
export function setAuthCookies(jar: CookieJar, tokens: { accessToken: string; refreshToken: string; expiresIn: number }) {
    jar.set(ACCESS_COOKIE, tokens.accessToken, { ...base, maxAge: tokens.expiresIn })
    jar.set(REFRESH_COOKIE, tokens.refreshToken, { ...base, maxAge: 60 * 60 * 24 * 30 })
}
