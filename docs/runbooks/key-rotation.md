# Runbook: keys and certificates - the Data Protection key ring (C-15), passkeys (C-02), SAML certificates (C-01)

The API, Worker and tools share one Data Protection key ring (`WW_DataProtection__KeyPath`, the `dpkeys` volume). It
protects stored secrets (SMTP and sign-in provider secrets, MFA secrets), sign-in tickets and cookies, and protected
email bodies. From Run 2 the keys can be encrypted at rest with a certificate the licensee holds (decision D7).

## What the licensee does once
1. Create a certificate with a private key, RSA 2048 bits or more, valid for several years, for example:
   `openssl req -x509 -newkey rsa:3072 -nodes -keyout dp.key -out dp.crt -days 3650 -subj "/CN=wrenchwell-keyring"`
   then `openssl pkcs12 -export -inkey dp.key -in dp.crt -out dp_keys.pfx` (choose a long password) and delete `dp.key`.
2. Put `dp_keys.pfx` and a file `dp_keys.pw` holding that password (one line) in `WW_SECRETS_DIR`, readable only by the
   administrator who runs the containers (mode 0400, folder 0700).
3. Run `scripts/ops/preflight.sh`: it reports the certificate and its expiry (OK), or `WARN key ring not encrypted`
   when it is missing.
4. Start with `docker compose -f compose.yaml -f compose.key-protection.yaml up -d` (host mode: set
   `WW_DataProtection__CertificateFile` and `WW_DataProtection__CertificatePasswordFile` to the two paths). New keys
   are now written encrypted. If the certificate is set but cannot be opened, the services refuse to start and name
   the setting (never the password).
5. Re-protect the keys written before step 4 (they stay readable, but in plaintext):
   `docker compose -f compose.yaml -f compose.key-protection.yaml run --rm tools dp-keys-rotate --backup-dir /backups/dp-keys-before-rotate`
   It copies the original key files to the backup folder first, then rewrites each plaintext key with its master key
   encrypted to the certificate. Keys are not revoked, so everything protected earlier still opens. It refuses, and
   changes nothing, when no certificate is set, the certificate cannot be loaded or has no private key, or the backup
   folder is inside the key folder. Restart the API and Worker, check sign-in works, then move the backup folder to
   protected storage or delete it: it holds the old keys in plaintext.
6. Back up `dp_keys.pfx` and `dp_keys.pw` separately from the database backups (password manager or key vault). The
   backup script archives only the key folder (`keys.tar`), never the certificate. Without the certificate the keys in
   a backup cannot be read; keep it for the life of the data.

## Restore order
Restore the certificate first, then the backup (docs/runbooks/restore.md step 0).

## Replacing an expiring certificate
An expired certificate still encrypts and decrypts; preflight warns. Moving to a different certificate needs the old
one to stay available for reading the existing keys, which Run 2 does not automate: create the certificate with a long
validity (step 1) and keep it. Replacing a certificate is a listed follow-on.

## What "Key ring not encrypted" on About means
The About page shows "Key ring not encrypted" when no certificate is configured, and "Encrypted with a certificate"
when one is. Every API and Worker start also logs a warning naming `DataProtection:CertificateFile` while it is unset.

## Passkeys: the relying party id (C-02)
Passkeys do not use the Data Protection key ring for anything stored: only their public keys are kept, and the 5-minute
challenges are Data Protection tokens, so a lost or replaced key ring only fails a ceremony in progress. A passkey is
bound to the relying party id, the host of the public address (`Notifications:PublicBaseUrl`, in the compose set
`WW_PUBLIC_URL`, host `WW_PUBLIC_HOSTNAME`). **Changing the host name invalidates every passkey.** Before a rename,
tell the organizations' administrators; after it, people sign in with their authenticator app or a recovery code, or
an administrator resets their second factor, and they add their passkeys again. There is nothing to rotate for
passkeys themselves; a person removes a lost authenticator's passkey on My account (its row is kept as history).

## SAML identity provider certificate rollover (C-01)
An organization's SAML identity provider signs its responses with a certificate the IdP rotates. Wrenchwell keeps at
most **two** signing certificates per provider (the current one and its replacement) and accepts a response signed by
either. The organization's administrator does the rollover on the **Single sign-on providers** page (`/admin/sso`),
with no help from the installation's IT person:
1. When the IdP publishes the new certificate, paste the IdP's new metadata (or both certificates in PEM) on the
   provider and save. Expired certificates and keys weaker than RSA 2048 or EC P-256 are refused; a third certificate
   is refused ("Keep to two signing certificates").
2. After the IdP has switched to signing with the new certificate, edit the provider again with only the new
   certificate.
Each change is audited with the certificates' SHA-256 fingerprints and expiry dates only. Certificate expiry is
checked when the provider is saved, not at sign-in: the stored certificates are the trust anchor
(`CertificateValidationMode.None`, no revocation check, `Saml.cs`), so a stored certificate that expires later keeps
validating signatures until the administrator replaces it, and any later save of the provider is refused until the
expired certificate is replaced. A response signed with a certificate that is not stored is refused
(`saml_signature_invalid` in the security events). Nothing is fetched from the IdP: there is no automatic metadata
refresh, so watch the IdP's announcement of a new certificate.

## Not covered
Hardware security modules, cloud key vaults and Windows DPAPI for the shipped containers (D7).
