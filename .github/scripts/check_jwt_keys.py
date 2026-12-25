#!/usr/bin/env python3
"""Checks how a deployment hands out the keys access tokens are signed and checked with.

The code cannot see a deployment as a whole: a component does not know that another one lacks the public key, or was
given the private one. This does, for the two ways the stack is deployed:

  check_jwt_keys.py compose <file>             the output of `docker compose config --format json` ("-" for stdin)
  check_jwt_keys.py manifests <file> [...]     rendered Kubernetes manifests, with the Secret they use

It fails when
  - a component other than Identity can read the private key, or the private key is not in a Secret;
  - two components have different public keys, or an entry is not a public P-256 key;
  - Identity has no private key, or no component has a public one;
  - a component is still given the secret tokens used to be signed with, which nothing reads any more;
  - the private key is readable here (the server's is encrypted) and its public half is not in the list.
A component is anything that is given JwtSettings__Issuer, which all that check tokens need. Values are never printed.

Standard library only for compose; the manifests need PyYAML. The last check uses openssl.
"""

import base64
import binascii
import json
import re
import subprocess
import sys

ISSUER = "JwtSettings__Issuer"
PRIVATE = "JwtSettings__PrivateKey"
PUBLIC = "JwtSettings__PublicKeys__"
OLD_SECRET = "JwtSettings__SecretKey"
IDENTITY = "identity-api"
PRIVATE_ENTRY = "jwt-private-key"
COMPONENTS = 7

# How the DER form of every public P-256 key begins; the 64 bytes of the point follow (JwtEcdsaKeys has the same).
P256_PREFIX = bytes.fromhex("3059301306072a8648ce3d020106082a8648ce3d030107034200") + b"\x04"

# Stands for a value that is there but cannot be read, such as an entry of the encrypted Secret.
HIDDEN = object()


def der(value):
    """The bytes of a key given as a PEM block or as the base64 text inside it; None when it is neither."""
    text = "".join(line for line in value.splitlines() if not line.startswith("-----"))
    try:
        return base64.b64decode("".join(text.split()), validate=True)
    except (binascii.Error, ValueError):
        return None


def is_public_key(value):
    data = der(value)
    return data is not None and len(data) == 91 and data.startswith(P256_PREFIX)


def public_half(private):
    """The DER form of the public half, or None when openssl cannot read the key."""
    data = der(private)
    if data is None:
        return None
    result = subprocess.run(["openssl", "pkey", "-inform", "DER", "-pubout", "-outform", "DER"],
                            input=data, capture_output=True, check=False)
    return result.stdout if result.returncode == 0 else None


def problems_in(components):
    """components: name -> {setting: value}, an empty value meaning not set."""
    found = []
    using = {name: env for name, env in components.items() if env.get(ISSUER)}
    if len(using) != COMPONENTS:
        found.append(f"expected {COMPONENTS} components with {ISSUER}, found {len(using)}: {', '.join(sorted(using))}")

    for name, env in sorted(components.items()):
        if env.get(PRIVATE) and name != IDENTITY:
            found.append(f"{name} is given {PRIVATE}; only {IDENTITY} may have the private key")
        if OLD_SECRET in env:
            found.append(f"{name} is given {OLD_SECRET}, which nothing reads; tokens are signed with the key pair only")

    lists = {}
    for name, env in sorted(using.items()):
        keys = {setting: value for setting, value in env.items() if setting.startswith(PUBLIC) and value}
        for setting, value in sorted(keys.items()):
            if not isinstance(value, str) or not is_public_key(value):
                found.append(f"{name}: {setting} is not a public P-256 key (the one-line text of a PUBLIC KEY block)")
        lists[name] = frozenset(value if isinstance(value, str) else setting for setting, value in keys.items())
    identity_keys = lists.get(IDENTITY, frozenset())
    for name, keys in sorted(lists.items()):
        if keys != identity_keys:
            found.append(f"{name} does not have the same public keys as {IDENTITY}")

    identity = components.get(IDENTITY, {})
    private = identity.get(PRIVATE)
    if not private:
        found.append(f"{IDENTITY} has no private key to sign access tokens with")
    if not identity_keys:
        found.append("no component has a public key to check access tokens with")
    if private and private is not HIDDEN:
        public = public_half(private)
        if public is None:
            found.append(f"{IDENTITY}: {PRIVATE} is not an unencrypted private key")
        elif public not in {der(key) for key in identity_keys if is_public_key(key)}:
            found.append(f"the public half of {IDENTITY}'s private key is not in the list of public keys")
    return found


def read_compose(path):
    with (sys.stdin if path == "-" else open(path, encoding="utf-8")) as file:
        config = json.load(file)
    return {name: {key: value or "" for key, value in (service.get("environment") or {}).items()}
            for name, service in config["services"].items()}, []


def read_manifests(paths):
    import yaml

    documents = []
    for path in paths:
        with open(path, encoding="utf-8") as file:
            documents += [document for document in yaml.safe_load_all(file) if document]

    config_maps, secrets, workloads, found = {}, {}, {}, []
    for document in documents:
        kind, name = document.get("kind"), document["metadata"]["name"]
        if kind == "ConfigMap":
            config_maps[name] = {key: str(value) for key, value in (document.get("data") or {}).items()}
            # Whatever the setting is called: these blocks and a ConfigMap never go together.
            if PRIVATE in config_maps[name] or any(
                    re.search(r"-----BEGIN [A-Z ]*PRIVATE KEY", value) for value in config_maps[name].values()):
                found.append(f"ConfigMap/{name} holds a private key; it belongs in the Secret")
        elif kind == "Secret":
            entries = {key: base64.b64decode(value).decode() for key, value in (document.get("data") or {}).items()} \
                if "sops" not in document else {key: HIDDEN for key in document.get("data") or {}}
            entries.update({key: HIDDEN if "sops" in document else value
                            for key, value in (document.get("stringData") or {}).items()})
            secrets[name] = entries
        elif kind in ("Deployment", "StatefulSet", "DaemonSet", "Job", "CronJob"):
            spec = document["spec"]["jobTemplate"]["spec"] if kind == "CronJob" else document["spec"]
            workloads[f"{kind}/{name}" if kind != "Deployment" else name] = spec["template"]["spec"]

    components = {}
    for name, pod in workloads.items():
        environment = components.setdefault(name, {})
        for container in (pod.get("initContainers") or []) + pod["containers"]:
            for source in container.get("envFrom") or []:
                if "secretRef" in source:
                    found.append(f"{name} takes the whole Secret {source['secretRef']['name']}, the private key included")
                else:
                    environment.update(config_maps.get(source["configMapRef"]["name"], {}))
            for entry in container.get("env") or []:
                reference = (entry.get("valueFrom") or {}).get("secretKeyRef")
                if not reference:
                    environment[entry["name"]] = str(entry.get("value") or "")
                    continue
                environment[entry["name"]] = secrets.get(reference["name"], {}).get(reference["key"], "")
                # Under another name it is the same key, and an entry that is not there yet counts as well.
                if reference["key"] == PRIVATE_ENTRY and (name, entry["name"]) != (IDENTITY, PRIVATE):
                    found.append(f"{name} reads {PRIVATE_ENTRY} as {entry['name']}; only {IDENTITY} may")
        for volume in pod.get("volumes") or []:
            if (volume.get("secret") or {}).get("secretName") in secrets and not volume["secret"].get("items"):
                found.append(f"{name} mounts the whole Secret, the private key included")
    return components, found


def main(arguments):
    if len(arguments) == 2 and arguments[0] == "compose":
        components, found = read_compose(arguments[1])
    elif len(arguments) >= 2 and arguments[0] == "manifests":
        components, found = read_manifests(arguments[1:])
    else:
        print(__doc__, file=sys.stderr)
        return 2
    found += problems_in(components)
    for problem in found:
        print("FAIL:", problem)
    if not found:
        identity = components[IDENTITY]
        keys = sum(1 for setting, value in identity.items() if setting.startswith(PUBLIC) and value)
        print(f"access token keys ok: {keys} public key(s) in {COMPONENTS} components, private key only in {IDENTITY}")
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
