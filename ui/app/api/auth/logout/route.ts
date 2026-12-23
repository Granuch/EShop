import { cookies } from "next/headers";
import { NextResponse } from "next/server";
import { gatewayFetch } from "@/lib/api";
import { currentRefreshToken, forgetRefreshes } from "@/lib/tokenRefresh";

export async function POST() {
    const refreshToken = (await cookies()).get("refresh_token")?.value

    if(refreshToken) {
        // Another tab may have exchanged this token a moment ago; then the token that replaced it is the one to revoke.
        const current = await currentRefreshToken(refreshToken)
        forgetRefreshes(refreshToken)
        // Signing out locally must not depend on the gateway answering.
        await gatewayFetch("/api/v1/auth/revoke-token", {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({RefreshToken: current})
        }).catch(() => undefined)
    }

    const res = NextResponse.json({ok:true})
    res.cookies.delete("access_token")
    res.cookies.delete("refresh_token")
    return res
}
