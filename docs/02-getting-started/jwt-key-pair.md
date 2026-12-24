# Signing access tokens with a key pair (operator's guide)

How to move production from the shared secret (HS256) to a key pair (ES256) without signing anybody out, how to check
each step, how to go back, and how to change a key later. Why the move is worth making is in
[ADR-009](../03-architecture/architecture-decisions.md#adr-009-sign-access-tokens-with-a-key-pair); the settings and the
format of a key are in
[Security Architecture](../03-architecture/security-architecture.md#signing-the-shared-secret-and-the-key-pair).

The commands run in bash and use the names of [k3s-deployment.md](k3s-deployment.md); add
`--context granuch-server` to `kubectl` and `flux` if it is not your default context. Compose has
[its own section](#docker-compose).

---

## What goes where

| What | Where | Who gets it | A change restarts |
|---|---|---|---|
| Private key | `jwt-private-key` in `deploy/overlays/server/infra/secrets.enc.yaml` (SOPS) | `identity-api` only | **Nothing**: restart `identity-api` by hand |
| Public keys | `JwtSettings__PublicKeys__0` (and `__1`) under `eshop-config` in `deploy/overlays/server/apps/kustomization.yaml` | All seven components | All seven |
| How new tokens are signed | `JwtSettings__SigningAlgorithm` under `identity-config` in the same file | `identity-api` only | `identity-api` |
| The old shared secret | `jwt-secret-key` in `secrets.enc.yaml` | All seven, until release 3 | Nothing |

A public key is not a secret and is committed as plain text. The private key exists only in the encrypted file and in the
cluster: do not send it to anyone, and do not paste it anywhere.

## The switch in short

| | What changes | Tokens accepted | New tokens |
|---|---|---|---|
| Before | – | HS256 | HS256 |
| [Preparation](#preparation-create-the-key-pair) | The owner creates the key pair | HS256 | HS256 |
| [Release 1](#release-1-every-component-learns-the-public-key) | The code, the public key everywhere, the private key in Identity | Both | HS256 |
| [Release 2](#release-2-identity-signs-with-the-private-key) | One setting | Both | ES256 |
| [Release 3](#release-3-remove-the-shared-secret) | The shared secret goes: **a code change that is not written yet** | ES256 | ES256 |

**Never put two of these into one release.** During a deploy the components restart at different moments, and Identity
must not sign with a key that a component has not been given yet: that component would answer 401 to everyone signed in.

**The protection starts with release 3.** Until then a token made with a leaked shared secret still works.

Nobody has to sign in again at any point. The refresh token that keeps a visitor signed in is not a JWT, and the switch
does not touch it.

---

## Preparation: create the key pair

Do this before the branch with the key pair is merged, so that release 1 brings the keys along. It can also wait:
without the keys Identity starts and signs with HS256 as before, and then the keys go out later as a release of their
own. **Release 2 has to wait for them either way.**

On the server, because changing the encrypted file needs the age key, in a clone of the repository on the branch that
will be released:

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

Put the printed line into `deploy/overlays/server/apps/kustomization.yaml`, where the empty entry is waiting:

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
`access token keys ok: HS256, 1 public key(s) in 7 components, private key only in identity-api` for the server. It
refuses a public key that is not one, a private key handed to anything but Identity, and `ES256` without a private key.
It cannot compare the two halves on the server's behalf, because it cannot decrypt the file: that is what the check
above is for.

## Release 1: every component learns the public key

Merge the branch. Every component now accepts both kinds of token, and Identity still signs with the shared secret.

**Check** when `flux get kustomizations` shows everything ready:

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

**Do not go on to release 2 until all eight lines are the same.** Identity compares the private key with its own list
only when it starts with `ES256`, and nothing compares the lists of the others.

Then run the [token check](#checking-a-token). It must show `"alg":"HS256"` and 200 on every line.

**Going back:** the ordinary rollback. No token has been signed with the new key yet.

## Release 2: Identity signs with the private key

At any time after release 1 has been checked. In `deploy/overlays/server/apps/kustomization.yaml`:

```yaml
      - JwtSettings__SigningAlgorithm=ES256
```

Commit and merge it on its own. Only `identity-api` restarts. Everybody stays signed in: a token signed before the
switch works until it expires, within 15 minutes, and the next one is signed with the new key.

**Check** with the [token check](#checking-a-token): it must show `"alg":"ES256"` with a `kid`, and 200 on every line.
A 401 there means that component does not have the public key: [go back](#going-back-from-release-2) first, look for the
reason afterwards.

If the new `identity-api` pod does not start, the old one keeps serving and nobody notices. The reason is in its log:

```bash
kubectl -n eshop logs -l app.kubernetes.io/name=identity-api --prefix --tail=50 | grep JwtSettings
```

### Going back from release 2

Set `JwtSettings__SigningAlgorithm=HS256` again and release it, or run the Rollback workflow with the commit of
release 1. **Leave the keys where they are**: tokens signed with the private key are still in use, and they work for as
long as the public key is in the list. Nobody has to sign in again.

**Do not roll back past release 1** while such tokens are in use. The older code does not accept them, so everyone
signed in would get 401 until their token expires. If it has to be done, go back to `HS256` first and wait 15 minutes.

## Release 3: remove the shared secret

**This is a code change, and it is not part of the branch that brought the key pair.** Every component still refuses to
start without `jwt-secret-key`, so taking the secret out of the settings alone would stop the whole shop. Somebody has
to write the change first. It covers:

- `EShopJwtAuthentication` (accept only ES256, and refuse to start without a public key), `AccessTokenSigning` and
  `JwtSettings` in Identity, `NotificationConfigurationGuard`, `JwtSecretGuard`, and `SecretKey` in every
  `appsettings*.json`;
- the tests that sign with HS256: `TestAccessToken`, the HS256 half of `AccessTokenValidationContract`,
  `SigningSwitchTests`, the startup guard tests, `PaymentRefundAndSecurityTests` and Basket's
  `ProblemDetailsContractTests`;
- `jwt-secret-key` in the seven manifests of `deploy/base/apps` and in `make-secrets.sh`; `JWT_SECRET_KEY` in the
  compose files and `.env.example`, where the key pair stops being optional; the setting `SigningAlgorithm` itself;
- the documentation that describes both ways, this page included.

Release it **at least a day after release 2**. The last old token is gone after 15 minutes; the rest of the day is for
noticing a problem while going back is still one setting.

**Check** with the [token check](#checking-a-token), as after release 2.

**Going back** from release 3 means its previous commit, which needs `jwt-secret-key` again. So leave the value in
`secrets.enc.yaml` for this release and remove it (`sops unset "$secret" '["stringData"]["jwt-secret-key"]'`) in a
later one, when nothing will go back any more.

### Until release 3 is written

If the shared secret may have leaked, it can be made worthless without waiting for the code. Once release 2 has been
running for more than 15 minutes, no valid token is signed with it, so it can be replaced by a new random value that
nobody has seen:

```bash
printf '"%s"' "$(openssl rand -hex 32)" | sops set --value-stdin "$secret" '["stringData"]["jwt-secret-key"]'
```

Release that, then restart all seven:

```bash
kubectl -n eshop rollout restart deploy/{api-gateway,identity-api,catalog-api,basket-api,ordering-api,payment-api,notification-api}
```

Tokens made with the leaked value stop working, and nobody signed in notices. The seven components still share a secret,
so this is no substitute for release 3.

---

## Changing the key later

When somebody who could read the private key should no longer be able to, or simply as routine. **Three releases**, for
the same reason as above:

1. **Add the new public key.** Create a pair with the commands of [Preparation](#preparation-create-the-key-pair), but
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

   Check that every component has it, as after release 1, with `printenv JwtSettings__PublicKeys__1`.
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

cut -d. -f1 <<< "$token" | tr '_-' '/+' | base64 -d 2> /dev/null; echo      # {"alg":"HS256",… or {"alg":"ES256","kid":…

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

The same settings come from the env file, and the same order applies:

| Variable | Given to |
|---|---|
| `JWT_PRIVATE_KEY` | `identity-api` only |
| `JWT_PUBLIC_KEY_0`, `JWT_PUBLIC_KEY_1` | All seven; `_1` is for changing the key |
| `JWT_SIGNING_ALGORITHM` | `identity-api` only; `HS256` when absent |

An env file from before the key pair works unchanged. To switch:

1. Create the pair and add both halves to the env file:

   ```bash
   one_line() { grep -v -- '-----' | tr -d '\r\n'; }
   key=$(openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256)
   printf 'JWT_PRIVATE_KEY=%s\nJWT_PUBLIC_KEY_0=%s\n' \
     "$(one_line <<< "$key")" "$(openssl pkey -pubout <<< "$key" | one_line)" >> .env
   ```

   If the file came from `.env.example`, the same names are already in it, empty; the last line of a name counts. Then
   run `docker compose … up -d` with the files and profiles you normally use. All seven containers are recreated, so the
   shop is away for a moment, as after any change of a setting they share.
2. Set `JWT_SIGNING_ALGORITHM=ES256` and run the same command again. Only `identity-api` is recreated.

Going back is `HS256` and the same command. `.github/scripts/ci-env.sh` writes both halves into the env file it makes,
and `deploy/overlays/local/make-secrets.sh` does the same for a test cluster, so there only the algorithm is left to
change.

---

## When something goes wrong

| Symptom | Cause | Fix |
|---|---|---|
| `identity-api` does not start: `… is ES256, but JwtSettings:PrivateKey is not configured` | `jwt-private-key` is missing from the Secret, or its name is misspelt | Add it as in [Preparation](#preparation-create-the-key-pair) |
| `identity-api` does not start: `The public half of JwtSettings:PrivateKey (key id …) is not in JwtSettings:PublicKeys` | The two halves are from different pairs | Compare them as in [Preparation](#preparation-create-the-key-pair) and correct the one that is wrong |
| A component does not start: `… is not a PUBLIC KEY on the P-256 curve`, or `… not a PRIVATE KEY …` | The value was cut off or is a placeholder, or the private key is in the older `EC PRIVATE KEY` format | Take the one-line text again |
| Signed-in requests to one component answer 401, the others work | It does not have the public key Identity signs with | Go back to `HS256`, then repeat the check of release 1 |
| The `kid` in new tokens does not change after a new `jwt-private-key` | A changed Secret restarts nothing | `kubectl -n eshop rollout restart deploy/identity-api` |
