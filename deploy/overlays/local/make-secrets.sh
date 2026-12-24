#!/usr/bin/env bash
# Writes the two generated files of a local or test cluster, both gitignored; never commit them:
#   secrets.env          fresh random credentials, among them the private key access tokens can be signed with
#   jwt-public-key.env   the public half of that key, which every component is given
# Leaves an existing secrets.env alone (pass --force to replace it), but adds the private key to one written before
# the key pair existed. The public half is always worked out from the private one, so the two cannot disagree.
set -euo pipefail

dir="$(cd "$(dirname "$0")" && pwd)"
out="$dir/secrets.env"
public="$dir/jwt-public-key.env"

# Hex only: the values go into connection strings, where ; = and quotes would need escaping.
rand() { od -An -N"$1" -tx1 /dev/urandom | tr -d ' \n'; }

# A key without its PEM marker lines and line breaks: the one-line form JwtEcdsaKeys accepts.
one_line() { grep -v -- '-----' | tr -d '\r\n'; }
new_private_key() { openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 2>/dev/null | one_line; }

umask 077
if [ -f "$out" ] && [ "${1:-}" != "--force" ]; then
  if grep -q '^jwt-private-key=.' "$out"; then
    echo "$out exists; leaving it (use --force to replace)"
  else
    private_key="$(new_private_key)"
    rest="$(grep -v '^jwt-private-key=' "$out")"
    printf '%s\njwt-private-key=%s\n' "$rest" "$private_key" > "$out"
    echo "$out exists; added the missing jwt-private-key to it (use --force to replace all of it)"
  fi
else
  private_key="$(new_private_key)"
  cat > "$out" <<END
identity-db-password=$(rand 24)
catalog-db-password=$(rand 24)
ordering-db-password=$(rand 24)
payment-db-password=$(rand 24)
notification-db-password=$(rand 24)
redis-password=$(rand 24)
rabbitmq-username=eshop
rabbitmq-password=$(rand 24)
jwt-secret-key=$(rand 32)
jwt-private-key=$private_key
internal-service-api-key=$(rand 32)
seed-admin-password=Local-$(rand 8)-Admin1!
smtp-username=
smtp-password=
smtp-from-email=noreply@eshop.local
# The placeholders .env.example uses: Payment requires test-mode-shaped Stripe keys when Stripe is on, and
# nothing here calls Stripe.
stripe-secret-key=sk_test_REPLACE_ME
stripe-publishable-key=pk_test_REPLACE_ME
stripe-webhook-secret=whsec_REPLACE_ME
seq-admin-password=$(rand 12)
grafana-admin-password=$(rand 12)
duckdns-token=
END
  echo "wrote $out"
fi

public_key="$(sed -n 's/^jwt-private-key=//p' "$out" | openssl base64 -d -A | openssl pkey -inform DER -pubout | one_line)"
printf 'JwtSettings__PublicKeys__0=%s\n' "$public_key" > "$public"
echo "wrote $public"
