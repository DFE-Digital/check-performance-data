# TLS cipher suites

A public endpoint of the service must accept AEAD cipher suites only. An AEAD suite has `GCM`,
`CCM` or `CHACHA20` in its name. A CBC suite is open to padding-oracle attacks. TLS 1.0 and
TLS 1.1 have no AEAD suite, so an endpoint must refuse them. No pipeline makes this check. Run it
by hand.

## Where TLS ends

A browser connects to Azure Front Door. Front Door opens a second TLS connection to the cluster
ingress, which is the origin.

| Endpoint | Hostname | Where the TLS settings are |
|---|---|---|
| Front Door custom domain | Each entry of `domains` in `terraform/domains/environment_domains/config/`, under the zone. `apex` is the zone itself. | The `tls` block of `azurerm_cdn_frontdoor_custom_domain` in the `domains/environment_domains` module of [terraform-modules](https://github.com/DFE-Digital/terraform-modules) |
| Cluster ingress | `origin_hostname` in the same files | The ingress controller of the cluster, in [teacher-services-cloud](https://github.com/DFE-Digital/teacher-services-cloud) |

This repository does not hold the module. `make domains-init` copies it into
`terraform/domains/environment_domains/vendor/`, and git ignores that folder. Change the module
in its own repository.

The platform team owns the cluster ingress. Its TLS settings apply to each service on the cluster.
Ask the platform team for a change.

## Check an endpoint

`scripts/check-tls-ciphers.sh` lists the cipher suites that an endpoint accepts at TLS 1.2 and
TLS 1.3. It also makes one connection each at TLS 1.1 and TLS 1.0. It needs OpenSSL and GNU
`timeout`. It does not support LibreSSL. On macOS, GNU coreutils supplies `timeout`. Give it one
or more hostnames. Add `:port` for a port that is not 443. It does not accept an IPv6 address.

    bash scripts/check-tls-ciphers.sh check-performance-data.education.gov.uk check-performance-data-production.teacherservices.cloud

| Exit code | Meaning |
|---|---|
| 0 | Each endpoint accepts AEAD suites only. |
| 1 | An endpoint accepts a suite that is not AEAD. The output marks each one `NOT AEAD`. |
| 2 | The scan did not run, or it is not complete for an endpoint. Do the scan again. |

`TLS_SCAN_TIMEOUT_SECONDS` sets the time limit for one connection. The default is 10.

The scan is not complete when a connection gives no suite and no refusal. A refusal is one of
three TLS alerts from the server: handshake failure, protocol version or insufficient security. A
reply with a TLS version that the connection did not offer is also a refusal. At TLS 1.0 such a
reply is not a refusal, because the script cannot offer SSL 3.0. A different alert, a timeout or
a closed connection is not a refusal. The result is the same if the local OpenSSL cannot offer a
TLS version.

The check finds only the suites that the local OpenSSL can offer. The first lines of the output
give the size of the offer. A default OpenSSL build cannot offer 3DES or RC4 suites. An old
OpenSSL cannot offer the TLS 1.3 suites that have no encryption. The output then has a `WARNING`
line, and the scan does not check those suites.

Each connection offers each key exchange group that the local OpenSSL lists. An old OpenSSL
cannot list its groups. The output then has a `WARNING` line, and each connection offers the
default groups only. Each connection offers the default signature algorithms only. A server can
accept a suite only with a group or a signature algorithm outside the offer. The scan does not
find that suite.

If the servers behind a hostname have different settings, one scan can miss a suite.

For each endpoint, the script makes one connection for each accepted suite, and at most four
more. It sends no HTTP request.

Check both hostnames of each environment after a change to the TLS settings of Front Door or of
the cluster ingress.
