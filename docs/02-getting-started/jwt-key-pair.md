# Signing access tokens with a key pair (operator's guide)

How a deployment is given the keys its access tokens are signed and checked with, how to check that they are in place, how
to change a key without signing anybody out, and what to do when one has leaked. Why it is a key pair is in
[ADR-009](../03-architecture/architecture-decisions.md#adr-009-sign-access-tokens-with-a-key-pair); the settings and the
format of a key are in [Security Architecture](../03-architecture/security-architecture.md#signing-the-key-pair).

Identity signs with the private key (ES256). The gateway and all six services check with the public one. **Nothing else is
accepted**, and a component without a public key does not start.

The commands run in bash and use the names of [k3s-deployment.md](k3s-deployment.md); add
`--context granuch-server` to `kubectl` and `flux` if it is not your default context. Compose has
[its own section](#docker-compose), and so does [`dotnet run`](#running-services-without-containers).

---

## What goes where

| What | Where | Who gets it | A change restarts |
|---|---|---|---|
| Private key | `jwt-private-key` in `deploy/overlays/server/infra/secrets.enc.yaml` (SOPS) | `identity-api` only | **Nothing**: restart `identity-api` by hand |
| Public keys | `JwtSettings__PublicKeys__0` (and `__1`) under `eshop-config` in `deploy/overlays/server/apps/kustomization.yaml` | All seven components | All seven |

A public key is not a secret and is committed as plain text. The private key exists only in the encrypted file and in the
cluster: do not send it to anyone, and do not paste it anywhere.

---

## Creating a key pair

On the server, because changing the encrypted file needs the age key, in a clone of the repository. Do it in one session:
the server clears a user's files in `/dev/shm` when their last session ends.

```bash
export SOPS_AGE_KEY_FILE=<path to the age key>
secret=deploy/overlays/server/infra/secrets.enc.yaml
one_line() { grep -v -- '-----' | tr -d '\r\n'; }     # a key as one line, without the BEGIN and END lines

# 1. A new key pair, kept in memory (/dev/shm) and never on the disk.
umask 077
key=$(mktemp /dev/shm/jwt.XXXXXX)
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$key"

# 2. The private half goes straight into the encrypted file.
printf '"%s"' "$(one_line < "$key")" | sops set --value-stdin "$secret" '["stringData"]["jwt-private-key"]'

# 3. The public half is printed: one line that begins with MFkwEwYH.
openssl pkey -in "$key" -pubout | one_line; echo

rm "$key"
```

`--value-stdin` keeps the key out of the process list and the shell history. The encrypted file is now the only copy,
and the age key opens it. No other backup is needed: a lost signing key is replaced, not recovered.

Put the printed line into `deploy/overlays/server/apps/kustomization.yaml`:

```yaml
      - JwtSettings__PublicKeys__0=MFkwEwYH…
```

Check that the two halves belong together. Both commands must print the same line:

```bash
sops decrypt --extract '["stringData"]["jwt-private-key"]' "$secret" \
  | openssl base64 -d -A | openssl pkey -inform DER -pubout | one_line; echo
sed -n 's/.*JwtSettings__PublicKeys__0=//p' deploy/overlays/server/apps/kustomization.yaml
```

Then commit the two files. `deploy/validate.sh`, which CI also runs, must say
`access token keys ok: 1 public key(s) in 7 components, private key only in identity-api` for the server. It refuses a
public key that is not one, a missing key, and a private key handed to anything but Identity. It cannot compare the two
halves on the server's behalf, because it cannot decrypt the file: that is what the check above is for.

**On a running deployment this is not how a key is replaced:** see [Changing the key](#changing-the-key).

## Checking that every component has the keys

When `flux get kustomizations` shows everything ready:

```bash
# Every component has the public key: the same line seven times.
for app in api-gateway identity-api catalog-api basket-api ordering-api payment-api notification-api; do
  kubectl -n eshop rollout status "deploy/$app" --timeout=5m > /dev/null
  printf '%-18s ' "$app"; kubectl -n eshop exec "deploy/$app" -- printenv JwtSettings__PublicKeys__0
done

# Identity has the private key that belongs to it: the same line once more. The private key itself is not printed.
kubectl -n eshop exec deploy/identity-api -- sh -c \
  'printenv JwtSettings__PrivateKey | openssl base64 -d -A | openssl pkey -inform DER -pubout -outform DER | base64 -w0'; echo
```

---

## Changing the key

When somebody who could read the private key should no longer be able to, or simply as routine. **Three releases, never
two of them in one:** during a deploy the components restart at different moments, and Identity must not sign with a key
that a component has not been given yet, or that component answers 401 to everyone signed in.

Nobody has to sign in again at any point. The refresh token that keeps a visitor signed in is not a JWT, and changing the
key does not touch it.

1. **Add the new public key.** Create a pair with the commands of [Creating a key pair](#creating-a-key-pair), but
   store the private half as `jwt-private-key-next`, a name that nothing reads:

   ```bash
   printf '"%s"' "$(one_line < "$key")" | sops set --value-stdin "$secret" '["stringData"]["jwt-private-key-next"]'
   ```

   It must not replace `jwt-private-key` yet: this release restarts Identity, which would start to sign with it while
   other components still wait for its public half. Put the public half next to the old one, and release:

   ```yaml
         - JwtSettings__PublicKeys__0=<old public key>
         - JwtSettings__PublicKeys__1=<new public key>
   ```

   [Check that every component has it](#checking-that-every-component-has-the-keys), with
   `printenv JwtSettings__PublicKeys__1`.
2. **Sign with the new key.** Move the private half to its real name, and release:

   ```bash
   printf '"%s"' "$(sops decrypt --extract '["stringData"]["jwt-private-key-next"]' "$secret")" \
     | sops set --value-stdin "$secret" '["stringData"]["jwt-private-key"]'
   sops unset "$secret" '["stringData"]["jwt-private-key-next"]'
   ```

   A changed Secret restarts nothing, so once Flux has applied it (`flux get kustomizations`):

   ```bash
   kubectl -n eshop rollout restart deploy/identity-api
   ```

   The [token check](#checking-a-token) now shows another `kid`.
3. **Remove the old public key**, 15 minutes later or more: the new one takes its place in `__0`, and `__1` goes.

Going back from step 2 is `git revert` of its commit and another restart. After step 3 it is no longer possible.

### If the private key has leaked

Speed matters more than a few refused requests, so do it in **one** release: create a new pair, store the new private
key, and replace the old public key in `__0` instead of adding a second one. The changed list restarts all seven
components, and Identity picks up the new private key as it does. From then on nothing accepts a token signed with the
old key. Everyone signed in gets 401 until their token would have expired, 15 minutes at most, or until they sign in
again.

Refresh tokens are not affected, and the storefront gets a new token by itself when the old one expires. If whoever took
the key also had access to Identity or its database, deal with that as well: a new key alone does not lock them out.

---

## Checking a token

Signs in as an administrator without two-factor sign-in, shows how the new token is signed, and asks each component for
something. Needs `curl` and `jq`.

```bash
kubectl -n eshop port-forward svc/api-gateway 7000:8080 > /dev/null & sleep 2

read -rp 'Email: ' email; read -rsp 'Password: ' password; echo
token=$(jq -n --arg email "$email" --arg password "$password" '{$email, $password}' \
  | curl -s http://localhost:7000/api/v1/auth/login -H 'Content-Type: application/json' -d @- | jq -r .accessToken)

cut -d. -f1 <<< "$token" | tr '_-' '/+' | base64 -d 2> /dev/null; echo      # {"alg":"ES256","kid":…

for path in account/profile products/deleted basket/admin/carts orders payments notifications; do
  printf '%-20s ' "$path"
  curl -s -o /dev/null -w '%{http_code}\n' -H "Authorization: Bearer $token" "http://localhost:7000/api/v1/$path"
done

unset password token; kill %1
```

The six paths belong to Identity, Catalog, Basket, Ordering, Payment and Notification, and each request passes the
gateway first, which checks the token too. All must answer 200. **401** means that the gateway or that component
refuses the token; when every line says so, it is the gateway. **403** means that the token is fine but the account is
not an administrator.

With two-factor sign-in on, take the token from the browser instead (developer tools, the cookie `access_token`), put it
into `token` and carry on from the `cut` line. Do not paste a token into a website to decode it.

---

## Docker Compose

The same settings come from the env file, and Compose refuses to render without the first two:

| Variable | Given to |
|---|---|
| `JWT_PRIVATE_KEY` | `identity-api` only |
| `JWT_PUBLIC_KEY_0`, `JWT_PUBLIC_KEY_1` | All seven; `_1` is for changing the key |

`.github/scripts/ci-env.sh` writes both halves into the env file it makes, and `deploy/overlays/local/make-secrets.sh`
does the same for a test cluster. To add them to an env file of your own:

```bash
one_line() { grep -v -- '-----' | tr -d '\r\n'; }
key=$(openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256)
printf 'JWT_PRIVATE_KEY=%s\nJWT_PUBLIC_KEY_0=%s\n' \
  "$(one_line <<< "$key")" "$(openssl pkey -pubout <<< "$key" | one_line)" >> .env
```

If the file came from `.env.example`, the same names are already in it, empty; the last line of a name counts.

## Running services without containers

`dotnet run`, an IDE and `dotnet ef` need the keys as well, because no key is in the repository. Take the two values from
the env file above and set them for every process you start; only Identity reads the private one:

```bash
export JwtSettings__PublicKeys__0=<JWT_PUBLIC_KEY_0>
export JwtSettings__PrivateKey=<JWT_PRIVATE_KEY>
```

In PowerShell that is `$env:JwtSettings__PublicKeys__0 = '…'`. In an IDE, put them into the git-ignored
`appsettings.Development.Local.json` next to each `appsettings.json`; all seven read it. The tests need none of this:
each run makes a pair of its own.

---

## Upgrading a deployment that still has the shared secret

Until December 2026 tokens were signed with a secret all components shared (HS256, `jwt-secret-key`, `JWT_SECRET_KEY`).
This version does not read it any more. To keep everybody signed in while upgrading, a deployment first has to run the
version before this one with the key pair in place and `JwtSettings__SigningAlgorithm=ES256` for at least 15 minutes,
which is how long the last old token lives. Upgrading straight from HS256 works too: requests answer 401 until each
visitor's token is renewed, 15 minutes at most.

The leftovers can go once nobody will go back to a version that needs them: `JWT_SECRET_KEY` and `JWT_SIGNING_ALGORITHM`
in an env file, and in the server's Secret

```bash
sops unset "$secret" '["stringData"]["jwt-secret-key"]'
```

---

## When something goes wrong

| Symptom | Cause | Fix |
|---|---|---|
| A component does not start: `JwtSettings:PublicKeys is not configured` | It was given no public key | Set `JwtSettings__PublicKeys__0` (Compose: `JWT_PUBLIC_KEY_0`) |
| `identity-api` does not start: `JwtSettings:PrivateKey is not configured` | `jwt-private-key` is missing from the Secret, or its name is misspelt | Add it as in [Creating a key pair](#creating-a-key-pair) |
| `identity-api` does not start: `The public half of JwtSettings:PrivateKey (key id …) is not in JwtSettings:PublicKeys` | The two halves are from different pairs | Compare them as in [Creating a key pair](#creating-a-key-pair) and correct the one that is wrong |
| A component does not start: `… is not a PUBLIC KEY on the P-256 curve`, or `… not a PRIVATE KEY …` | The value was cut off or is a placeholder, or the private key is in the older `EC PRIVATE KEY` format | Take the one-line text again |
| Signed-in requests to one component answer 401, the others work | It does not have the public key Identity signs with | Give it the key; [check them all](#checking-that-every-component-has-the-keys) |
| The `kid` in new tokens does not change after a new `jwt-private-key` | A changed Secret restarts nothing | `kubectl -n eshop rollout restart deploy/identity-api` |

A component that does not start leaves the old pod serving. The reason is in the new pod's log:

```bash
kubectl -n eshop logs -l app.kubernetes.io/name=identity-api --prefix --tail=50 | grep JwtSettings
```
