# Domain, documentation, and downloads hosting

Porkbun registration · Cloudflare DNS, Workers Static Assets docs, and proxy · R2 downloads.

This is the public maintainer runbook for `briosa.dev`, updated on 28 November 2026
after moving documentation hosting from GitHub Pages to Cloudflare Workers Static
Assets (see [briosa-docs#146](https://github.com/spatialanalyzer/briosa-docs/issues/146)).
Keep registrar billing, recovery codes, API tokens, R2 upload keys, and account
recovery contacts outside Git. See [Azure signing](release-signing.md) for the
independent signing infrastructure.

## Current deployment record

On 28 November 2026, `briosa.dev` moved from GitHub Pages + Cloud Connector to
Cloudflare Workers Static Assets (`briosa-docs`) with a read-only `GET`/`HEAD`
downloads proxy to `https://objects.briosa.dev`, and GitHub Pages was disabled
on `spatialanalyzer/briosa-docs`. For current publication and renewal results,
see [Publish and maintain R2 downloads](https://github.com/spatialanalyzer/briosa/actions/workflows/publish-r2.yml).

| URL | Observed response |
| --- | --- |
| `https://briosa.dev/` | 200, served by Cloudflare Workers Static Assets (`briosa-docs`) with Cloudflare-managed TLS |
| `https://www.briosa.dev/` | 301 to `https://briosa.dev/` via Cloudflare Single Redirect (path and query preserved; proxied `AAAA 100::`) |
| `https://briosa.dev/install` | 200, served by Cloudflare Workers Static Assets |
| `https://briosa.dev/downloads` and `/downloads/` | 200, proxied read-only from `objects.briosa.dev/index.html` with `no-store` and `no-transform` |
| `https://briosa.dev/downloads/catalog.json` | 200, proxied read-only from `objects.briosa.dev/catalog.json` with `no-store` and `no-transform` |
| `https://briosa.dev/downloads/catalog.json.signature.json` | 200, proxied read-only from `objects.briosa.dev/catalog.json.signature.json` with `no-store` and `no-transform` |

The checked documentation configuration uses `url: 'https://briosa.dev'`,
`baseUrl: '/'`, and `trailingSlash: false`, with `wrangler.jsonc` setting
`html_handling: "drop-trailing-slash"`, `not_found_handling: "404-page"`,
`workers_dev: false`, and `preview_urls: false`. The R2 bucket uses Standard
storage in Eastern North America, has an active public custom domain
`objects.briosa.dev`, and keeps its `r2.dev` public development URL disabled.

The following sections record the active configuration and recreation procedure.

## What you will have

| Address | Purpose | Hosted by |
| --- | --- | --- |
| `https://briosa.dev/` | Documentation home and documentation pages | Cloudflare Workers Static Assets (`briosa-docs`) |
| `https://www.briosa.dev/` | Redirects `301` to canonical `https://briosa.dev/` preserving path and query | Cloudflare Single Redirect (proxied `AAAA 100::`) |
| `https://briosa.dev/install` | Instructions for installing Briosa and using an enterprise mirror | Cloudflare Workers Static Assets (`briosa-docs`) |
| `https://briosa.dev/downloads` and `/downloads/` | Root of the public file namespace; R2-hosted file index | R2 (`objects.briosa.dev`), proxied by `workers/downloads-proxy.js` |
| `https://briosa.dev/downloads/catalog.json` | Shared catalog of server and installer packages | R2 (`objects.briosa.dev`), proxied by `workers/downloads-proxy.js` |
| `https://briosa.dev/downloads/catalog.json.signature.json` | Publisher signature for that catalog | R2 (`objects.briosa.dev`), proxied by `workers/downloads-proxy.js` |
| `https://briosa.dev/downloads/packages/...` | Versioned ZIPs, setup EXEs, checksums, and provenance | R2 (`objects.briosa.dev`), proxied by `workers/downloads-proxy.js` |
| `https://objects.briosa.dev/...` | R2 custom domain proxied by the Worker; exposes the same bucket root without `/downloads` | R2; publicly accessible |

The installer and enterprise mirrors use the **briosa.dev** addresses.
`objects.briosa.dev` is a routing dependency, not a separate source engineers
must configure. The Worker serves the file directly at the public address with
no download redirect.

For example, the public URL `/downloads/catalog.json` maps to the R2 object key
`catalog.json`. **There is no `downloads` folder inside the bucket.** The
`/downloads` prefix exists only on the public website URL. Configure the
installer with `https://briosa.dev/downloads/catalog.json` (without `www`), and
configure an Artifactory Generic remote mirror with the upstream directory
`https://briosa.dev/downloads/`.

R2 public buckets do not generate a directory listing at their root. To make
the bare `/downloads` address useful in a browser, the publisher uploads
`index.html` at the bucket root and `workers/downloads-proxy.js` maps both
`/downloads` and `/downloads/` to `/index.html`.

Retain stable GitHub Releases and their signed assets: every `publish` run
downloads the retained assets from GitHub Releases and reproduces the reviewed
catalog before upload. Missing release assets stop publication. The installer
reads the signed catalog rather than scraping GitHub Releases. Language clients
continue to use their NuGet, npm, or PyPI distribution channels.

### Cost and ownership

Use Cloudflare's **Free** website plan, **Workers Paid ($5/month minimum)**, and
**R2 Standard** storage. Workers Paid raises the static-asset limit from 20,000
to 100,000 files per Worker version (25 MiB per file, no published aggregate
size limit), includes 10 million Worker requests/month (for `/downloads` proxy and
non-asset fallback invocations), and serves static documentation assets without
billing Worker invocations; dynamic Worker requests and CPU time above the
included allowances incur additional charges. R2 includes 10 GB-month of storage, 1 million Class A operations,
and 10 million Class B operations monthly; internet egress is free. Domain
registration and renewal at Porkbun are separate.
[Workers Static Assets limits](https://developers.cloudflare.com/workers/platform/limits/#static-assets),
[R2 pricing](https://developers.cloudflare.com/r2/pricing/)

Record who owns domain renewal, billing, release publication, and signing-key
recovery. Use individual administrator accounts with MFA and store recovery
information in the project's approved password manager. This establishes
operational contacts; it does not decide the project's unresolved long-term
corporate stewardship.

## 1. Finish connecting Porkbun to Cloudflare DNS

1. Domain purchase at Porkbun is complete. Keep registration and renewal there; confirm auto-renewal and recovery access.
2. Use your existing Cloudflare account for both the domain's DNS zone and the R2 bucket.
3. If you have not already added the zone, use Cloudflare **Domains → Onboard a domain**, enter `briosa.dev`, and select **Free**. Review imported records. In Porkbun **Domain Management → briosa.dev → Details → Nameservers**, replace the existing nameservers with the exact values Cloudflare assigns. If you have completed this, proceed to the active-zone check. [Cloudflare domain setup](https://developers.cloudflare.com/dns/zone-setups/full-setup/setup/), [Porkbun nameserver instructions](https://kb.porkbun.com/article/22-how-to-change-nameservers)
4. Wait for the zone to show **Active**. For a fresh domain, remove only unwanted registrar parking records. For an existing domain, preserve mail and verification records. An existing DNSSEC delegation needs a coordinated migration; do not leave an old registrar DS record pointing at the previous DNS provider.
5. After DNS is working, enable DNSSEC in Cloudflare and follow its instructions to install the DS record at the registrar, if that is not handled automatically. [DNSSEC setup](https://developers.cloudflare.com/dns/dnssec/)

You do not need a registrar website package, a paid SSL certificate, Azure storage, or Azure Front Door for this design.

**Checkpoint:** Cloudflare reports an active zone, and the registrar shows the intended nameservers and renewal settings.

## 2. Host the documentation site on Cloudflare Workers Static Assets

Documentation is built with Docusaurus on Node.js 24 (`url: 'https://briosa.dev'`,
`baseUrl: '/'`, `trailingSlash: false`) and deployed from
[`spatialanalyzer/briosa-docs`](https://github.com/spatialanalyzer/briosa-docs)
using [`wrangler.jsonc`](https://github.com/spatialanalyzer/briosa-docs/blob/main/wrangler.jsonc)
and [`.github/workflows/deploy-workers.yml`](https://github.com/spatialanalyzer/briosa-docs/blob/main/.github/workflows/deploy-workers.yml).

### Worker and CI deployment setup

1. Enable **Workers Paid** on the Cloudflare account and create the `briosa-docs` Worker once.
2. Under **Manage Account → Account API Tokens**, create an account-owned token with
   **Individual Workers → Specified Workers → `briosa-docs` → Editor**.
3. In `spatialanalyzer/briosa-docs`, configure a `main`-restricted GitHub
   deployment environment named `cloudflare-workers` containing:
   - secret `CLOUDFLARE_API_TOKEN` (the scoped per-Worker Editor token)
   - variable `CLOUDFLARE_ACCOUNT_ID` (the owning Cloudflare Account ID)
4. Omit `routes` and `custom_domain` from `wrangler.jsonc` so CI deploys
   require no Zone permissions and never overwrite dashboard-managed hostnames.
   Pin `wrangler >= 4.34.0` in `package.json` / `package-lock.json` (required
   for >20,000 static asset files) and keep `workers_dev: false` and
   `preview_urls: false`.
5. Run `deploy-workers.yml` on `main` (via a `main` push or `workflow_dispatch`)
   and confirm it succeeds before routing live traffic to the Worker.

### Attach `briosa.dev` and redirect `www.briosa.dev`

1. Attach `briosa.dev` as a **Custom Domain** on the `briosa-docs` Worker in
   Cloudflare (**Workers & Pages → `briosa-docs` → Settings → Domains & Routes**).
   Cloudflare manages the proxied apex DNS record and automatically issues and
   renews the edge TLS certificate.
2. Under **Rules → Redirect Rules**, add a `301` Single Redirect matching
   `http.host eq "www.briosa.dev"` with dynamic target
   `concat("https://briosa.dev", http.request.uri.path)` and **Preserve query
   string** enabled.
3. Point `www` in Cloudflare DNS to a **proxied** originless placeholder record
   (`AAAA 100::`, TTL Auto) so Cloudflare's edge intercepts `www.briosa.dev`
   and executes the redirect rule.
4. Keep GitHub Pages disabled on `spatialanalyzer/briosa-docs` so GitHub does
   not hold an origin certificate or publish a duplicate site on `github.io`.

To recover from a bad site deployment, use the
[Worker rollback procedure](https://github.com/spatialanalyzer/briosa-docs/blob/main/README.md#rollback)
(`npx wrangler rollback --env=""`) and follow up with a revert PR on `main`.

**Checkpoint:** Run `node scripts/verify-hosting.mjs --mode workers --skip-downloads`
in `briosa-docs` and confirm `https://briosa.dev/`, `https://briosa.dev/install`,
docs `404` handling, and `https://www.briosa.dev/install?sa=2026.1.0529.7` (301)
all pass. Reserve the full check (without `--skip-downloads`, shown in
section 4) for after completing [Configure publishing access](#configure-publishing-access)
and the first `publish` run in [Publish or renew](#publish-or-renew).

## 3. Create R2 storage and its custom domain

1. In Cloudflare, open **R2 object storage** and activate R2 billing if prompted. A free usage allowance does not mean a hard spending cap.
2. Create a bucket named `briosa-downloads`, using **Standard** storage. Select the location appropriate for the project's release operations; record any jurisdiction choice.
3. Open the bucket's **Settings → Custom Domains → Add** and connect `objects.briosa.dev`. Let Cloudflare create its DNS record. Wait for the custom domain to become **Active**.
4. Leave the **Public Development URL** (`r2.dev`) disabled. The production access path is the custom domain. [R2 public buckets](https://developers.cloudflare.com/r2/buckets/public-buckets/)

The bucket is exposed through the `objects.briosa.dev` custom domain in the same Cloudflare zone and proxied read-only by `workers/downloads-proxy.js`. Keep the `r2.dev` public development URL disabled.

Use this object layout. Object keys have no leading slash:

```text
briosa-downloads                          R2 bucket
├── hosting-check.txt                     Immutable sentinel generated by publish-r2
├── index.html                            Browser downloads index generated by publish-r2
├── catalog.json
├── catalog.json.signature.json
├── installer-setups.json
├── keys/
│   ├── catalog-public.pem
│   └── catalog-publisher-sha256.txt
└── packages/
    ├── server/
    │   └── <SA-target>/<Briosa-version>/
    │       ├── briosa-<version>-sa-<target>-win-x64.zip
    │       ├── briosa-<version>-sa-<target>-win-x64.zip.sha256
    │       └── briosa-<version>-sa-<target>-win-x64.provenance.json
    └── installer/
        └── <Installer-version>/
            ├── briosa-installer-<version>-win-x64.zip
            ├── briosa-installer-<version>-win-x64.zip.sha256
            ├── briosa-installer-<version>-win-x64.provenance.json
            ├── briosa-installer-<version>-win-x64-setup.exe
            └── briosa-installer-<version>-win-x64-setup.exe.sha256
```

Do **not** manually upload `hosting-check.txt` or `index.html` through the
dashboard: `publish-r2.yml` generates exact bytes for both and refuses to
overwrite an existing immutable object such as `hosting-check.txt` if its bytes
differ. Let the first `publish` run create them, then verify
`https://objects.briosa.dev/hosting-check.txt`,
`https://briosa.dev/downloads/hosting-check.txt`, and
`https://briosa.dev/downloads` over HTTPS.

Everything in this bucket is intended for public delivery. Keep signing secrets, credentials, unapproved builds, vendor binaries, and private release backups elsewhere. Do not configure automatic deletion of retained packages.

## 4. Route the downloads namespace to R2

Because Cloudflare Workers Custom Domains make the Worker itself the origin for
`briosa.dev`, Zone Cloud Connector rules do not bypass the Worker Custom
Domain, and Zone URL Rewrite rules execute before the Worker. Instead,
[`workers/downloads-proxy.js`](https://github.com/spatialanalyzer/briosa-docs/blob/main/workers/downloads-proxy.js)
proxies only `/downloads` and `/downloads/*` (configured via
`assets.run_worker_first: ["/downloads", "/downloads/*"]` in `wrangler.jsonc`):

- **Static docs path unchanged:** Requests outside `/downloads` that match
  static documentation assets (and browser navigation `404` pages served by
  `not_found_handling: "404-page"`) are served directly from Cloudflare Workers
  Static Assets with zero Worker invocations. Non-navigation requests for
  missing paths outside `/downloads` (such as a plain `GET /catalog.json`) can
  invoke the Worker, which falls back to `env.ASSETS.fetch(request)` and returns
  the same HTTP `404` with the Docusaurus `404.html` page.
- **Read-only pass-through:** For `/downloads` and `/downloads/*`, the Worker
  accepts only `GET` and `HEAD` (returning `405 Method Not Allowed` for other
  methods), never holds an R2 write/delete binding, and streams responses
  directly from `https://objects.briosa.dev`:
  - `/downloads` and `/downloads/` → `https://objects.briosa.dev/index.html`
  - `/downloads/<rest>` → `https://objects.briosa.dev/<rest>`
- **Byte-for-byte preservation (`no-transform`):** The Worker forwards
  `Range`, `If-Range`, `If-Match`, `If-None-Match`, `If-Modified-Since`,
  `If-Unmodified-Since`, `Accept`, and `Accept-Encoding` headers and appends
  `no-transform` to `Cache-Control` on proxied responses. `no-transform` prevents Cloudflare Web Analytics
  (`beacon.min.js`) and other edge HTML transforms from modifying
  `/downloads/index.html` or other verified download responses.
- **No Zone URL Rewrite or Cloud Connector rules:** Keep URL Rewrite and Cloud
  Connector rules removed for `briosa.dev` so requests reach the Worker with
  their original `/downloads` prefix intact.

Enable **Always Use HTTPS** for browser requests. Installer and Artifactory
configuration must still contain the final `https://` URL; their success must
not depend on that HTTP redirect.
[Always Use HTTPS](https://developers.cloudflare.com/ssl/edge-certificates/additional-options/always-use-https/)

**Checkpoint (after completing [Configure publishing access](#configure-publishing-access) and the first `publish` run in [Publish or renew](#publish-or-renew)):** Run `node scripts/verify-hosting.mjs --mode workers` in
`briosa-docs` and confirm:

| Public request | Expected result | Object key, if R2 |
| --- | --- | --- |
| `https://briosa.dev/` | Documentation homepage (200) | — |
| `https://www.briosa.dev/install?sa=2026.1.0529.7` | 301 to `https://briosa.dev/install?sa=2026.1.0529.7` | — |
| `https://briosa.dev/install` | Installation instructions from the docs site (200) | — |
| `https://briosa.dev/downloads` and `/downloads/` | R2 file index (200, `no-store`, `no-transform`) | `index.html` |
| `https://briosa.dev/downloads/index.html` | Exact R2 bytes (200, `no-store`, `no-transform`) | `index.html` |
| `https://briosa.dev/downloads/hosting-check.txt` | Direct 200 response with the test file | `hosting-check.txt` |
| `https://briosa.dev/downloads/catalog.json` | Direct JSON response (`no-store`, `no-transform`) | `catalog.json` |
| `https://briosa.dev/downloads/packages/does-not-exist-briosa-check.zip` | R2 404; no docs fallback or redirect | Missing object |
| `https://briosa.dev/catalog.json` | Docs 404; outside the R2 namespace | — |

## 5. Set cache behavior for metadata and packages

Create two **Cache Rules** targeting `objects.briosa.dev`. Cloudflare evaluates
Cache Rules against the URL passed to the Worker's `fetch()` call
(`https://objects.briosa.dev/...`), so these rules govern both direct R2-origin
requests and public `https://briosa.dev/downloads/...` requests proxied by
`workers/downloads-proxy.js`.

**Rule 1 — Keep catalog metadata and the downloads index fresh.** Select **Bypass cache** for:

```text
(http.host eq "objects.briosa.dev"
 and raw.http.request.uri.path in {
   "/catalog.json" "/catalog.json.signature.json" "/installer-setups.json" "/" "/index.html"
 })
```

**Rule 2 — Cache immutable packages.** Select **Eligible for cache**, respect the origin's Cache-Control header, and use this match:

```text
(http.host eq "objects.briosa.dev"
 and starts_with(raw.http.request.uri.path, "/packages/"))
```

Avoid a broader rule that overrides the metadata bypass.
[Cache Rules settings](https://developers.cloudflare.com/cache/how-to/cache-rules/settings/),
[Cloudflare Cache Rules with Workers](https://developers.cloudflare.com/cache/interaction-cloudflare-products/workers/)

Set these HTTP metadata values when uploading objects:

| Objects | Content-Type | Cache-Control |
| --- | --- | --- |
| Catalog, signature, and setup metadata | `application/json` | `no-store` |
| Generated file index | `text/html; charset=utf-8` | `no-store` |
| Versioned ZIPs | `application/zip` | `public, max-age=31536000, immutable` |
| Versioned setup EXEs | `application/octet-stream` | `public, max-age=31536000, immutable` |
| Versioned provenance | `application/json` | `public, max-age=31536000, immutable` |
| Versioned checksum files | `text/plain` | `public, max-age=31536000, immutable` |

Our publication process must never reuse an immutable path for different bytes. Headers do not enforce this on the storage account; publisher tooling must enforce it.

Do not put Cloudflare Access login, CAPTCHA, browser challenges, or HTML response rewriting on the download paths. Test with the actual installer, not just a browser. If zone-wide bot settings challenge non-browser downloads, adjust the applicable feature; do not assume an exception is available for every feature on the Free plan. Same-origin download links and the Windows installer do not require a broad CORS policy.

## Release publication and renewal

Azure signing is configured separately; use the [signing runbook](release-signing.md)
and the [catalog contract](../architecture/release-catalog.md). The reviewed
[`public-source.json`](../../eng/signing/public-source.json) now contains the actual
catalog URL and public key. Its SHA-256 fingerprint is recorded in the signing
runbook. Never upload a private key or local test signing identity.

1. Obtain approved, finalized server/installer release ZIPs (containing
   Authenticode-signed binaries) and their rebuilt checksums and provenance from
   the release workflows; the publisher verifies Authenticode signatures on the
   extracted binaries and checks each archive against its catalog hash.
   Dispatch-only validation builds and `unsigned-*` artifacts are not approved
   public releases.
2. Assemble the complete retained artifact tree with the layout in section 3.
   The catalog producer scans recursively; it does not merge with the currently
   hosted catalog. Keep old package entries needed for reinstall and repair.
3. Generate the catalog, sign it with the version-pinned Azure key for 30 days,
   and verify exact bytes against the pinned public key.
4. Use an R2 upload credential with Object Read & Write access restricted to
   `briosa-downloads`, held in a protected publishing environment or secret manager.
   Record the account's actual S3 API endpoint privately with the credential.
   No AWS account is needed for R2's S3-compatible API. [R2 CLI setup](https://developers.cloudflare.com/r2/get-started/cli/)
5. Upload immutable payloads/provenance/checksums first. Never overwrite an existing
   versioned object with different bytes or use a destructive bucket-wide sync.
6. Publish the matching `catalog.json` and `catalog.json.signature.json` last,
   using the cache rules above. Preserve a private release rollback record.
   Two-object publication is not atomic; readers reject a mismatched pair and can
   refresh after synchronization. Do not weaken verification to conceal that window.
7. Fetch the public catalog/signature and every referenced payload to verify size,
   hashes, publisher, expiry, HTTPS, and absence of redirects. Repeat through the
   enterprise mirror. Update `/install` only after a real release is available.

The signing workflows create GitHub releases. The separate
[R2 workflow](../../.github/workflows/publish-r2.yml) publishes the reviewed
[canonical catalog](../../eng/publishing/catalog.json) and its referenced release
files. All server and installer entries share this one publisher and
concurrency group. Do not add another repository-owned catalog writer.

### Conventional installer setup

The installer release also supplies
`briosa-installer-<version>-win-x64-setup.exe` and its `.exe.sha256` file.
Stage them beside the installer ZIP under `packages/installer/<version>/`.
Record the exact version, object path, size, and SHA-256 in
[`eng/publishing/installer-setups.json`](../../eng/publishing/installer-setups.json),
in the same reviewed change that adds the installer ZIP to the canonical catalog.
Every setup must correspond to a retained installer package. The publisher downloads
the stable GitHub release, validates the setup's timestamped Windows publisher and
version, checks its reviewed hash and adjacent checksum, and uploads it immutably
before publishing download links. It never replaces an existing setup with new bytes.

The public `installer-setups.json` supplies browser download metadata. Initial
setup trust comes from Windows Authenticode; this file is not covered by the
catalog's detached signature. Catalog-driven updates continue to use the verified
ZIP and the existing signed-catalog contract. Setup metadata is checked against
the reviewed repository file, served with no-store headers, retained across
publication, and cannot be changed by scheduled renewal. Include it in any explicit
Cloudflare metadata-cache bypass rule. A first deployment of this metadata requires
mode `publish`, even when its list is initially empty.

The conventional setup installs per-user, creates a Start menu shortcut and
Installed apps uninstaller, and retains settings and package stores on uninstall.
The `/install` button should link directly to the immutable public setup object
only after that object is verified. Portable ZIP downloads remain available.

### Configure publishing access

Create an R2 Object Read & Write token scoped only to briosa-downloads. Store
its S3 Access Key ID and Secret Access Key as R2_ACCESS_KEY_ID and
R2_SECRET_ACCESS_KEY secrets in the briosa repository's r2-publication
environment, which admits only branch main and is used only by the R2 workflow's
publish job. Set the R2_ACCOUNT_ID environment variable there to the owning account
ID. Never commit the token, its S3 secret, or a credentials export. The
catalog-only Azure identity briosa-github-r2 and the version-pinned key sign the
catalog; the R2 token cannot sign a trusted catalog by itself, and the environment
cannot sign executables. The workflow has no object-deletion operation. See the
[signing runbook](release-signing.md#github-oidc-and-environments) for the
environment's Azure variables.

### Publish or renew

1. Publish an approved stable signed GitHub release. Use a new version when signed
   package bytes change; never replace an existing release's ZIP with a new build.
2. Stage its ZIP, checksum, and provenance under the bucket-relative package path
   in a local public directory. Include retained releases. Generate catalog.json
   there using New-ReleaseCatalog.ps1, then copy its exact bytes into
   eng/publishing/catalog.json and review the change through a PR.
3. Merge the catalog update and dispatch publish-r2.yml on main with mode publish.
   The workflow downloads the exact GitHub release assets, checks Windows publisher
   signatures and all checksums, and reproduces the canonical catalog before upload.
4. Immutable objects use conditional creation. Existing objects must contain
   identical bytes. The workflow verifies them through the public downloads route
   before updating any catalog metadata.
5. The catalog, its 30-day Azure signature, and the browser index publish last with
   no-store cache headers. Conditional ETag writes reject concurrent changes.
   Both public and origin metadata URLs must return the exact bytes without redirects.

The publisher also supplies hosting-check.txt, keys/catalog-public.pem, and
keys/catalog-publisher-sha256.txt. The fingerprint is SHA-256 of the key's SPKI DER
bytes, rather than the PEM file text. The downloads index links release notes and
developer artifacts on GitHub; only actual release packages enter the catalog.
Installer validation builds are not public installer releases.

Every Monday at 06:17 UTC, mode renew re-signs the unchanged catalog for another
30 days. Renewal refuses to publish a changed canonical catalog. At 06:47 UTC
daily, a separate credential-free check verifies the public signature, exact
catalog bytes, cache headers, and at least seven remaining days of validity.
Maintainers should enable GitHub Actions failure notifications for these workflows
and inspect failures promptly. GitHub schedules can be delayed and can be disabled
after repository inactivity; the schedule alone is not a service availability guarantee.

The workflow retains before/after metadata snapshots as run artifacts. A failure
between catalog and signature writes leaves a temporarily mismatched pair that
clients reject. Rerun publish from a fresh working directory: when the remote
catalog matches the reviewed canonical bytes, the publisher can repair the
signature, including an expired signature. A different existing catalog must
verify before it can be replaced, and all its entries must be retained unchanged.
The publisher never automatically removes releases or rolls the catalog back.
If an immutable object contains unexpected bytes, stop and investigate instead
of deleting or overwriting it.

R2's conditional object writes and metadata support are documented in
[S3 compatibility](https://developers.cloudflare.com/r2/api/s3/api/).
Object Read & Write credentials apply to the S3 API; they are not a general
Cloudflare management token. [R2 authentication](https://developers.cloudflare.com/r2/api/tokens/)

The publisher identifies itself with a Briosa User-Agent header. During the first
publication, Cloudflare returned HTTP 403 / error 1010 for Python's generic
urllib header, while the identified publisher and the installer's native .NET
HTTP client returned HTTP 200 for the same package. Keep that client identity;
do not impersonate a browser or disable zone-wide protections to work around a
publisher failure. Error 1010 identifies Browser Integrity Check rejection.
[Cloudflare error 1010](https://developers.cloudflare.com/support/troubleshooting/http-status-codes/cloudflare-1xxx-errors/error-1010/)

| Cadence | Maintenance |
| --- | --- |
| Every release | Verify final public bytes, signatures, mirror behavior, and install instructions |
| Weekly, including weeks without releases | Re-sign the retained catalog for 30 days and publish its matching signature |
| Daily | Check metadata validity (fails once fewer than seven days remain) |
| Monthly | Review provider costs, package retention, account recovery access, and public TLS certificates on `briosa.dev`, `www.briosa.dev`, and `objects.briosa.dev` |
| Before domain renewal | Check registrar renewal settings and payment method |
| After trust or credential changes | Revalidate publication, installation, installer updates, and enterprise access |

Cloudflare automatically issues and renews the managed edge certificate for the
`briosa.dev` Worker Custom Domain and `objects.briosa.dev` R2 Custom Domain
without requiring a DNS-only maintenance window. Verify that no restrictive CAA
records block Cloudflare's issuing CAs and review edge certificate health during
monthly checks. GitHub Pages is disabled on `spatialanalyzer/briosa-docs`.

## Enterprise mirrors

Engineers use the ordinary installer. Enterprise repository administrators configure the mirror once; they do not need to build a customized installer or distribute custom configuration as the primary workflow.

Create a **Generic remote repository** in Artifactory with these proposed settings:

| Setting | Value |
| --- | --- |
| Repository key | `briosa-remote` |
| Upstream URL | `https://briosa.dev/downloads/` |
| Upstream authentication | Anonymous |
| Repository layout | Generic; preserve paths without translation |
| List Remote Artifacts | Off; discovery uses the catalog |
| Store Artifacts Locally | On for caching, subject to the freshness check below |
| Metadata Retrieval Cache Period | Start at 60 seconds where applicable |
| Missed Retrieval Cache Period | Start at 60 seconds |

The engineer's catalog address becomes:

```text
https://YOUR-COMPANY.jfrog.io/artifactory/briosa-remote/catalog.json
```

Use the raw repository address, not the Artifactory web UI. The remote caches on demand; configuring it does not pre-download every package. [Artifactory remote repositories](https://docs.jfrog.com/artifactory/docs/remote-repositories)

### Prove mutable metadata freshness

Do not assume a setting called “Metadata Retrieval Cache Period” automatically classifies Briosa's custom JSON files as expiring metadata. JFrog distinguishes metadata from ordinary immutable artifacts. Test both `catalog.json` and `catalog.json.signature.json` across a publication and a signature-only renewal. Lowering a timer alone is not proof. [Artifactory cache behavior](https://docs.jfrog.com/artifactory/docs/remote-repositories#cache-settings-for-remote-repositories)

If the Generic remote retains stale JSON, have the administrator establish a tested metadata refresh procedure. A simple diagnostic alternative is disabling **Store Artifacts Locally**, which streams through Artifactory without its local artifact cache. For an enterprise that requires cached/offline operation, use an administrator-managed synchronization into a Generic local repository with the same file layout until reliable remote refresh is established. In either case, the engineer continues to use the standard installer and one internal catalog address.

In the installer, open **Settings → Package sources**, enter the internal URL, configure its approved authentication, and confirm the Briosa publisher fingerprint. Settings save automatically. Keep installer updates using the shared source unless the enterprise deliberately provides a separate installer catalog. An unchanged mirror retains Briosa's publisher public key; it does not need the private signing key. See [implemented enterprise settings](https://github.com/spatialanalyzer/briosa-installer/blob/main/docs/administration.md).

Validate both server installation and installer updates from a test workstation whose permitted network access is internal only. Check that every request stays on the configured source. Also test metadata renewal after the cache interval; stale or expired signatures must not be accepted. A first successful installation does not prove future updates will work.

For offline distribution, copy a complete catalog/signature/package tree before disconnecting. Cached files alone do not extend signature validity. Plan fresh signed metadata before expiry for future acquisition and repair; already installed packages remain separately verifiable offline.
