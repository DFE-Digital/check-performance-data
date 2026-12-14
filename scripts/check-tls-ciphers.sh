#!/usr/bin/env bash

set -eu

### Check that TLS endpoints accept no CBC cipher suites ###
#
# A CBC cipher suite is open to padding-oracle attacks. An AEAD suite (GCM, CCM or
# ChaCha20-Poly1305) is not. TLS 1.0 and TLS 1.1 have no AEAD suite.
#
# For each endpoint the script offers each TLS 1.2 suite that the local OpenSSL has. It records
# the suite that the server selects, removes that suite from the offer, and connects again. It
# stops when the server refuses the offer. It does the same for TLS 1.3. It then makes one
# connection each at TLS 1.1 and TLS 1.0. Each connection offers each key exchange group that
# the local OpenSSL lists. The result has only suites that the local OpenSSL can offer.
# A refusal is one of three TLS alerts from the server: handshake failure, protocol version or
# insufficient security. A reply with a TLS version that the connection did not offer is also a
# refusal. At TLS 1.0, only the alert is a refusal.
# A WARNING line in the output means that the local OpenSSL cannot make the full offer.
# See docs/technical/security/tls-cipher-suites.md.
#
# Run this from the repo root:
#   bash scripts/check-tls-ciphers.sh <host[:port]> [<host[:port]> ...]
# TLS_SCAN_TIMEOUT_SECONDS sets the time limit for one connection. The default is 10.
# Exit 0: each endpoint accepts AEAD suites only.
# Exit 1: an endpoint accepts a suite that is not AEAD. Each one is listed.
# Exit 2: the scan did not run, or a connection gave no suite and no refusal.

readonly DEFAULT_PORT=443
readonly DEFAULT_TIMEOUT_SECONDS=10
readonly AEAD_NAME_PATTERN='GCM|CCM|CHACHA20'
readonly LOWEST_SECURITY_LEVEL='@SECLEVEL=0'
readonly SUITE_OFFER="ALL:eNULL:!PSK:!SRP:$LOWEST_SECURITY_LEVEL"
readonly TLS13_NAME_PREFIX='TLS_'
readonly TLS13_SUITE_NAMES='TLS_AES_256_GCM_SHA384 TLS_CHACHA20_POLY1305_SHA256 TLS_AES_128_GCM_SHA256 TLS_AES_128_CCM_SHA256 TLS_AES_128_CCM_8_SHA256 TLS_SHA256_SHA256 TLS_SHA384_SHA384'
readonly PROTOCOL_LABEL_PREFIX='TLS '
readonly TLS13_LABEL="${PROTOCOL_LABEL_PREFIX}1.3"
readonly TLS13_FLAG='-tls1_3'
readonly TLS12_LABEL="${PROTOCOL_LABEL_PREFIX}1.2"
readonly TLS12_FLAG='-tls1_2'
readonly TLS11_FLAG='-tls1_1'
readonly TLS10_FLAG='-tls1'
readonly SINGLE_PROBE_PROTOCOLS="1.1:$TLS11_FLAG 1.0:$TLS10_FLAG"
readonly LOWEST_PROTOCOL_FLAG="$TLS10_FLAG"
readonly GROUP_LIST_PROTOCOL_FLAGS="$TLS12_FLAG $TLS13_FLAG"
readonly HANDSHAKE_FAILURE_ALERT=40
readonly PROTOCOL_VERSION_ALERT=70
readonly INSUFFICIENT_SECURITY_ALERT=71
readonly REFUSAL_ALERT_PATTERN="SSL alert number ($HANDSHAKE_FAILURE_ALERT|$PROTOCOL_VERSION_ALERT|$INSUFFICIENT_SECURITY_ALERT)([^0-9]|\$)"
readonly OTHER_VERSION_REPLY_PATTERN='SSL routines:[A-Za-z_]*:unsupported protocol'
readonly NO_SUITE='(NONE)'
readonly REFUSED='(REFUSED)'
readonly NO_ANSWER='(NO ANSWER)'
readonly TARGET_PATTERN='^[A-Za-z0-9][A-Za-z0-9.-]*(:[0-9]+)?$'
readonly TIMEOUT_PATTERN='^[1-9][0-9]*$'
readonly USAGE='usage: bash scripts/check-tls-ciphers.sh <host[:port]> [<host[:port]> ...]'

timeout_seconds="${TLS_SCAN_TIMEOUT_SECONDS:-$DEFAULT_TIMEOUT_SECONDS}"
tls12_offer=''
tls13_offer=''
group_offer=''
group_options=()
not_aead=0
incomplete=0
accepted=0

stop() {
  echo "ERROR: $*" >&2
  exit 2
}

probe() {
  local endpoint="$1" server_name="$2" protocol_flag="$3" tls12_suites="$4" tls13_suites="$5" output suite
  output="$(timeout "$timeout_seconds" openssl s_client -connect "$endpoint" -servername "$server_name" \
    "$protocol_flag" ${group_options[@]+"${group_options[@]}"} -cipher "$tls12_suites" \
    -ciphersuites "$tls13_suites" </dev/null 2>&1 || true)"
  suite="$(echo "$output" | sed -n 's/^New, .*Cipher is \(.*\)$/\1/p' | head -n 1)"
  if [ -n "$suite" ] && [ "$suite" != "$NO_SUITE" ]; then
    echo "$suite"
  elif echo "$output" | grep -Eq "$REFUSAL_ALERT_PATTERN"; then
    echo "$REFUSED"
  elif [ "$protocol_flag" != "$LOWEST_PROTOCOL_FLAG" ] && echo "$output" | grep -Eq "$OTHER_VERSION_REPLY_PATTERN"; then
    echo "$REFUSED"
  else
    echo "$NO_ANSWER"
  fi
}

probe_tls12_offer() {
  probe "$1" "$2" "$TLS12_FLAG" "$3:$LOWEST_SECURITY_LEVEL" "$tls13_offer"
}

probe_tls13_offer() {
  probe "$1" "$2" "$TLS13_FLAG" "$SUITE_OFFER" "$3"
}

without_suite() {
  echo "$1" | tr ':' '\n' | grep -Fvx -- "$2" | paste -sd: - || true
}

name_count() {
  echo "$1" | tr ':' '\n' | grep -c . || true
}

not_aead_count() {
  echo "$1" | tr ':' '\n' | grep -Evc "$AEAD_NAME_PATTERN" || true
}

record() {
  local label="$1" suite="$2"
  accepted=$((accepted + 1))
  if echo "$suite" | grep -Eq "$AEAD_NAME_PATTERN"; then
    echo "  $label  AEAD      $suite"
  else
    echo "  $label  NOT AEAD  $suite"
    not_aead=$((not_aead + 1))
  fi
}

record_no_answer() {
  echo "  $1  no answer"
  incomplete=$((incomplete + 1))
}

enumerate() {
  local endpoint="$1" server_name="$2" label="$3" probe_offer="$4" remaining="$5" suite next found=0
  while [ -n "$remaining" ]; do
    suite="$("$probe_offer" "$endpoint" "$server_name" "$remaining")"
    if [ "$suite" = "$NO_ANSWER" ]; then
      record_no_answer "$label"
      return 1
    fi
    [ "$suite" != "$REFUSED" ] || break
    next="$(without_suite "$remaining" "$suite")"
    [ "$next" != "$remaining" ] || stop "$endpoint selected $suite, which was not in the offer"
    remaining="$next"
    record "$label" "$suite"
    found=1
  done
  [ "$found" -eq 1 ] || echo "  $label  not accepted"
}

scan() {
  local endpoint="$1" server_name="$2" suite protocol label
  accepted=0

  enumerate "$endpoint" "$server_name" "$TLS12_LABEL" probe_tls12_offer "$tls12_offer" || return 0
  enumerate "$endpoint" "$server_name" "$TLS13_LABEL" probe_tls13_offer "$tls13_offer" || return 0

  for protocol in $SINGLE_PROBE_PROTOCOLS; do
    label="$PROTOCOL_LABEL_PREFIX${protocol%%:*}"
    suite="$(probe "$endpoint" "$server_name" "${protocol##*:}" "$SUITE_OFFER" "$tls13_offer")"
    if [ "$suite" = "$NO_ANSWER" ]; then
      record_no_answer "$label"
      return 0
    fi
    if [ "$suite" = "$REFUSED" ]; then
      echo "  $label  not accepted"
    else
      record "$label" "$suite"
    fi
  done

  if [ "$accepted" -eq 0 ]; then
    echo "  no suite accepted"
    incomplete=$((incomplete + 1))
  fi
}

[ "$#" -ge 1 ] || stop "$USAGE"
[[ "$timeout_seconds" =~ $TIMEOUT_PATTERN ]] \
  || stop "TLS_SCAN_TIMEOUT_SECONDS must be a whole number above zero"
for target in "$@"; do
  [[ "$target" =~ $TARGET_PATTERN ]] || stop "'$target' is not <host[:port]>. $USAGE"
done
command -v openssl >/dev/null || stop "openssl is not on the PATH"
command -v timeout >/dev/null || stop "timeout (GNU coreutils) is not on the PATH"

client_options="$(openssl s_client -help 2>&1 || true)"
for protocol in "$TLS12_FLAG" "$TLS13_FLAG" $SINGLE_PROBE_PROTOCOLS; do
  echo "$client_options" | grep -Eq -- "(^|[[:space:]])${protocol##*:}([[:space:]]|\$)" \
    || stop "this OpenSSL has no ${protocol##*:} option"
done

all_suites="$(openssl ciphers "$TLS12_FLAG" "$SUITE_OFFER" 2>/dev/null)" \
  || stop "this OpenSSL does not accept the suite list $SUITE_OFFER"
tls12_offer="$(echo "$all_suites" | tr ':' '\n' | grep -v "^$TLS13_NAME_PREFIX" | paste -sd: -)"
[ -n "$tls12_offer" ] || stop "this OpenSSL has no TLS 1.2 suite to offer"
[ "$(not_aead_count "$tls12_offer")" -gt 0 ] \
  || stop "this OpenSSL cannot offer a CBC suite, so it cannot find one"

for name in $TLS13_SUITE_NAMES; do
  if openssl ciphers "$TLS13_FLAG" -ciphersuites "$name" "$SUITE_OFFER" >/dev/null 2>&1; then
    tls13_offer="${tls13_offer:+$tls13_offer:}$name"
  fi
done
[ -n "$tls13_offer" ] || stop "this OpenSSL has no TLS 1.3 suite to offer"

group_offer="$(
  for protocol in $GROUP_LIST_PROTOCOL_FLAGS; do
    openssl list "$protocol" -tls-groups 2>/dev/null || true
  done | tr ':' '\n' | awk 'NF && !seen[$0]++' | paste -sd: - || true
)"
[ -z "$group_offer" ] || group_options=(-groups "$group_offer")

echo "Offer: $(name_count "$tls12_offer") $TLS12_LABEL suites, $(not_aead_count "$tls12_offer") not AEAD."
echo "Offer: $(name_count "$tls13_offer") $TLS13_LABEL suites, $(not_aead_count "$tls13_offer") not AEAD."
[ "$(not_aead_count "$tls13_offer")" -gt 0 ] \
  || echo "WARNING: this OpenSSL cannot offer the $TLS13_LABEL suites that have no encryption. The scan does not check them."
if [ -n "$group_offer" ]; then
  echo "Offer: $(name_count "$group_offer") key exchange groups."
else
  echo "WARNING: this OpenSSL cannot list its key exchange groups. Each connection offers the default groups only."
fi

for target in "$@"; do
  host="${target%%:*}"
  port="$DEFAULT_PORT"
  [ "$target" = "$host" ] || port="${target##*:}"
  echo "$host:$port"
  scan "$host:$port" "$host"
done

if [ "$not_aead" -gt 0 ]; then
  echo "FAIL: $not_aead accepted suite(s) are not AEAD."
fi
if [ "$incomplete" -gt 0 ]; then
  stop "the scan is not complete for $incomplete endpoint(s)"
fi
[ "$not_aead" -eq 0 ] || exit 1
echo "PASS: each endpoint accepts AEAD suites only."
