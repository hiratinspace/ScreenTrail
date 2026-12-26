# Rotating the vault's master key

The signing key for tokens and sessions has its own procedure, [below](#rotating-the-token-signing-key).

**What the vault is.** Integration credentials (a tenant's ConnectWise key, a Hudu key) are stored in
the backend's `integrations` table as ciphertext (ST-009). Each row's secret is sealed with its own data
key, and that data key is sealed with the deployment's master key, `Vault:MasterKey`. Only the process
that holds the master key can open a row, and only a provider worker ever asks it to; no route returns
any part of a credential, and nothing of one is kept outside the envelope.

**Why two layers.** Rotating the master key is then a rewrap of about forty bytes per row, with the
secret itself never decrypted into a new ciphertext, and a cloud KMS can take the outer layer over later
without the rows changing shape. Today the master key is configuration, because there is no cloud yet
(ST-007).

**Each secret is bound to its row.** Since 2026-11-15 the secret's layer is sealed with the tenant id,
the provider and the site's scheme, host and port as AES-GCM associated data, and the row records this in
`BindingVersion` (1). A bound row opens only for that tenant, provider and site: copied onto another
tenant's row, another provider or another host, or with its site changed to plain http, it is refused
with a message naming the row, and is never tried any other way. A read also refuses any site that is
not an absolute https address. A refused row is not a server error: publish, ticket search, company
mappings and Test connection each answer "Ask your ScreenTrail owner to connect it again in the web admin."
The owner, on that provider's card in the web admin, reads "Connect it again with Replace on this card."

**Only bound rows open.** `Vault:AllowLegacyRows` is `false` unless an operator sets it (ST-186). A new
deployment stores every credential bound, so it sets nothing, runs nothing extra, and its log has no
vault warning. Leave the setting out.

**A database with rows from before the binding.** The migration that added `BindingVersion` marked every
row stored until then `0` (a legacy row), and nothing in the service writes one since. With the setting
off, reads, the startup sweep and the rotation refuse such a row and leave it as it is. Each start logs a
`Vault sweep` warning with the row's id and its tenant's id (nothing else). The owner can connect that
integration again in the web admin, which stores it bound. Or the operator upgrades the rows, once:

1. **Set `Vault:AllowLegacyRows=true` and restart** (`Vault__AllowLegacyRows=true` in a container; with
   `deploy/`, one line in `api.env`, then `docker compose up -d api`). The sweep at that start seals every
   legacy row again in the bound form and records (table `vault_state`) that none is left. The sweep is
   on by default (`Vault:UpgradeOnStart`, which stays as it is).
2. **Check.** Run the upgrade command, with the same configuration:
   ```bash
   dotnet run --project src/ScreenTrail.Api -- --upgrade-vault-rows   # with deploy/: docker compose run --rm api --upgrade-vault-rows
   ```
   It must print `upgraded 0` and `legacy rows left: 0` and exit 0, and the log since the start must have
   no `Vault sweep` warning. If the sweep has not run yet the command upgrades the rows itself and prints
   how many; run it again. While any row is left it exits 1: the owner connects that integration again in
   the web admin, or, if the row is under a previous master key, put that key back first (below).
3. **Take the setting off again** (remove the line) and restart. The same check still prints
   `legacy rows left: 0`.

Once a sweep has found none left, a row marked legacy was written by something other than the service.
Reads, the rotation and later sweeps refuse it whatever the setting says and leave it as it is, and the
sweep logs a warning with its row id and tenant id. The owner reconnects that integration in the web
admin.

A legacy row that does not open (damaged, or under a master key this deployment does not hold) is left
as it is and the rest go on: the sweep logs a warning with its row id and tenant id, and `vault_state`
is recorded clear only when a fresh count finds no legacy row at all. Every rewrite (the sweep, the
upgrade command, the rotation) writes a row only if it is still the row it read, so a credential the
owner stores while one runs is kept.

**What the binding covers.** `BindingVersion` and `vault_state` are database fields. A bound row moved to
another tenant, provider or host does not open, and marking it legacy does not help, since its tag still
covers the binding it was sealed with. A row in the older form is refused while the setting is off,
whatever those fields say. Changing a site's host needs the credential stored again, which the owner's
route asks for anyway.

**When to rotate.** On a schedule the security lead sets (quarterly is ordinary), and immediately if the
key may have been seen: a laptop with the secrets store lost, a config dump pasted somewhere, a person
with access leaving.

## The procedure

Every step is reversible until step 5, and a second run of step 4 is the check that the first finished.

1. **Make a new key.** Thirty-two random bytes, base64:
   ```bash
   openssl rand -base64 32
   ```
   The service checks both keys when it starts and refuses to start with a key that is not 32 bytes of
   base64, or with `Vault:PreviousMasterKey` set to the same key as `Vault:MasterKey`; the message names
   the setting, never the key.
2. **Configure both keys.** The one in use becomes the previous key; the new one becomes current.
   Where the deployment reads configuration (user secrets in development, environment variables in a
   container:
   ```bash
   dotnet user-secrets set "Vault:PreviousMasterKey" "<the key in use until now>"
   dotnet user-secrets set "Vault:MasterKey" "<the new key>"
   ```
   ```bash
   export Vault__PreviousMasterKey='<the key in use until now>'
   export Vault__MasterKey='<the new key>'
   ```
3. **Restart the service with both.** From this moment new credentials are sealed under the new key,
   and rows still under the previous key open as before. Nothing is unreadable at any point.
4. **Rewrap.** Once, from a shell with the same configuration:
   ```bash
   dotnet run --project src/ScreenTrail.Api -- --rotate-vault-keys
   ```
   It prints how many rows changed hands, then `rows not under the current key: N`, and exits without
   listening. "The same configuration" includes
   `Jwt:SigningKey`: the host checks it before any command runs, so without it the rewrap stops with a
   message naming the setting. A row that does not open (a damaged data key, say) is named by id, left
   as it is, and the rest are still rewrapped; the owner connects that integration again in the web
   admin. A legacy row is named and left too while `Vault:AllowLegacyRows` is off: upgrade it first
   (above). The command exits 1 while any row is not under the current key, whatever key it is under.
   Run it again: it should print `rotated 0` and `rows not under the current key: 0`. If it does not,
   either a row was named above, or something wrote a row under the previous key between the two runs,
   which means a process is still holding the old configuration; find it before going on.
5. **Drop the previous key.** Remove `Vault:PreviousMasterKey` and restart. Rows are now readable only
   under the new key; the old one can be destroyed.

A row whose `KeyId` matches neither configured key cannot be opened, and the service says so with the id
rather than sending a provider garbage. That is the state you are in if step 5 ran before step 4
finished; put the previous key back and repeat step 4.

## What this does not cover

- **The provider's own key.** Rotating our master key does not change the ConnectWise or Hudu
  credential itself. Rotating those is done at the provider and then stored here again by the tenant's
  owner, in the web admin's Integrations page (`PUT /v1/admin/integrations/{provider}`).
- **Who may store a credential.** Only the tenant's owner, from the web admin (signed-in session and
  CSRF header). A technician's device lists what is connected, tests the stored credential and chooses
  company mappings while publishing; asked to store or remove a credential it is refused with
  `403 owner_only`. Every credential and mapping change is recorded (who, when, which provider, which
  companies, never a secret) and shown on the owner's Integrations page. A mapping chosen by hand is
  saved only for a company the tenant's PSA and documentation platform each have, both checked with the
  provider first, and a device past 30 mapping changes in ten minutes is slowed and shown to the owner.
  A mapping a publish makes from an exact name match is saved only under the spelling of a company the
  PSA confirms; when the PSA has no such company or cannot answer, the article is filed and nothing is
  saved.

Exercised by `backend/tests/ScreenTrail.Api.Tests/Vault/KeyRotationTests.cs`, which does steps 2 to 5 in
memory: a row under the previous key opens before the rewrap and a new one goes under the current key
(step 3), every row opens under the current key alone after it (steps 4 and 5), a row under a key the
deployment no longer holds is refused with that key's id, and legacy rows are sealed again bound while
`Vault:AllowLegacyRows` is on. A row
that does not open is reported while the rest rotate, and a row under a third key is counted. The
binding, the setting's default and the upgrade above are exercised by `Vault/VaultBindingTests.cs`.

## Rotating the token signing key

`Jwt:SigningKey` signs the devices' access tokens, and two keys derived from it sign the web admin's
sessions and its sign-in nonces (ADR-0009). It must be random data written as base64 or hex, at least
32 bytes of it (`openssl rand -base64 48`, which is what `deploy/make-secrets.sh` writes); the service
refuses to start with anything else, a memorable phrase of the right length included, and its message
names the setting, never the key. The key is used as the bytes of its text, exactly as configured.

A device's refresh token and an invite code are random values kept as hashes, not signed, so they do not
change with this key. A refresh token is replaced by the next one each time the device signs in (ST-181),
whatever this key is. What it signs lives for a short time: an access token for `Jwt:AccessTokenLifetime`
(one hour by default; the service refuses less than 15 minutes or more than 24 hours), an admin session
for `Admin:SessionLifetime` (at most 24 hours), a sign-in nonce for `Admin:SignInNonceLifetime`.

1. **Make a new key:** `openssl rand -base64 48`.
2. **Configure both.** The key in use becomes `Jwt:PreviousSigningKey`, the new one `Jwt:SigningKey`,
   where the deployment reads its configuration (as for the vault's key above, `Jwt__PreviousSigningKey`
   and `Jwt__SigningKey` in a container). The previous key is held to the same rule as the key.
3. **Restart the service with both.** From then on everything is signed with the new key, and tokens,
   sessions and nonces signed with the previous one are still accepted until they run out. Nobody is
   signed out.
4. **Drop the previous key** once the longest of those lifetimes has passed since step 3 (24 hours
   covers every allowed setting), and restart. If the old key was leaked, drop it at once instead: every
   owner signs in again, and each device fetches a new access token at its next exchange, without a new
   invite.

Exercised by `backend/tests/ScreenTrail.Api.Tests/StartupTests.cs`: a key that is long enough but not
random is refused, keys made the ways the guides make them are accepted, a token signed before is still
valid (the key's bytes did not change), and a device token and an admin session signed under the previous
key are accepted while it is configured and refused once it is removed.
