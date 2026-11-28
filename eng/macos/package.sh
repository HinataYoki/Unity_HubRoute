#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
  echo "Usage: $0 <publish-dir> <output-dir> <rid> <version>" >&2
  exit 2
fi

PUBLISH_DIR="$1"
OUTPUT_DIR="$2"
RID="$3"
VERSION="$4"
BUILD_NUMBER="${BUILD_NUMBER:-1}"
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
APP_NAME="HubRoute"
EXPECTED_BUNDLE_IDENTIFIER="dev.hinatayoki.hubroute"
APP_BUNDLE="$OUTPUT_DIR/$APP_NAME.app"
TEMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/hubroute-package.XXXXXX")"
shopt -s nullglob dotglob

cleanup() {
  rm -rf "$TEMP_DIR"
}
fail_publish_output() {
  echo "NativeAOT publish output must contain $APP_NAME and libAvaloniaNative.dylib." >&2
  if [[ ${#PUBLISH_ENTRIES[@]} -gt 0 ]]; then
    printf '%s\n' "${PUBLISH_ENTRIES[@]}" >&2
  fi
  exit 1
}
trap cleanup EXIT

if [[ ! "$VERSION" =~ ^[0-9]+(\.[0-9]+){0,2}$ ]]; then
  echo "Invalid app version: $VERSION" >&2
  exit 1
fi
if [[ ! "$BUILD_NUMBER" =~ ^[0-9]+$ ]]; then
  echo "Invalid build number: $BUILD_NUMBER" >&2
  exit 1
fi

PUBLISH_ENTRIES=("$PUBLISH_DIR"/*)
[[ -f "$PUBLISH_DIR/$APP_NAME" && -x "$PUBLISH_DIR/$APP_NAME" ]] || fail_publish_output
[[ -f "$PUBLISH_DIR/libAvaloniaNative.dylib" ]] || fail_publish_output
for entry in "${PUBLISH_ENTRIES[@]}"; do
  case "$(basename "$entry")" in
    "$APP_NAME"|libAvaloniaNative.dylib) ;;
    *) fail_publish_output ;;
  esac
done

rm -rf "$APP_BUNDLE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"
install -m 0755 "$PUBLISH_DIR/$APP_NAME" "$APP_BUNDLE/Contents/MacOS/$APP_NAME"
install -m 0644 "$PUBLISH_DIR/libAvaloniaNative.dylib" "$APP_BUNDLE/Contents/MacOS/libAvaloniaNative.dylib"

ICONSET_DIR="$TEMP_DIR/$APP_NAME.iconset"
mkdir -p "$ICONSET_DIR"
ICON_SOURCE="$ROOT_DIR/src/HubRoute/Assets/HubRoute.png"
if [[ ! -f "$ICON_SOURCE" ]]; then
  echo "Missing icon source: $ICON_SOURCE" >&2
  exit 1
fi

while IFS=: read -r SIZE ICON_NAME; do
  sips -z "$SIZE" "$SIZE" "$ICON_SOURCE" --out "$ICONSET_DIR/$ICON_NAME" >/dev/null
done <<'ICONS'
16:icon_16x16.png
32:icon_16x16@2x.png
32:icon_32x32.png
64:icon_32x32@2x.png
128:icon_128x128.png
256:icon_128x128@2x.png
256:icon_256x256.png
512:icon_256x256@2x.png
512:icon_512x512.png
1024:icon_512x512@2x.png
ICONS

iconutil -c icns "$ICONSET_DIR" -o "$APP_BUNDLE/Contents/Resources/$APP_NAME.icns"

sed \
  -e "s|__SHORT_VERSION__|$VERSION|g" \
  -e "s|__BUNDLE_VERSION__|$BUILD_NUMBER|g" \
  "$ROOT_DIR/eng/macos/Info.plist" > "$APP_BUNDLE/Contents/Info.plist"
plutil -lint "$APP_BUNDLE/Contents/Info.plist"
BUNDLE_IDENTIFIER="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIdentifier' "$APP_BUNDLE/Contents/Info.plist")"
if [[ "$BUNDLE_IDENTIFIER" != "$EXPECTED_BUNDLE_IDENTIFIER" ]]; then
  echo "Unexpected CFBundleIdentifier: $BUNDLE_IDENTIFIER" >&2
  exit 1
fi

SIGNED=0
NOTARIZED=0
SIGNING_IDENTITY="${MACOS_SIGNING_IDENTITY:-}"
APPLE_KEY_BASE64="${APPLE_API_KEY_P8_BASE64:-}"
APPLE_KEY_ID="${APPLE_API_KEY_ID:-}"
APPLE_ISSUER_ID="${APPLE_API_ISSUER_ID:-}"

if [[ -n "$APPLE_KEY_BASE64" || -n "$APPLE_KEY_ID" || -n "$APPLE_ISSUER_ID" ]]; then
  if [[ -z "$APPLE_KEY_BASE64" || -z "$APPLE_KEY_ID" || -z "$APPLE_ISSUER_ID" ]]; then
    echo "APPLE_API_KEY_P8_BASE64, APPLE_API_KEY_ID, and APPLE_API_ISSUER_ID must be set together." >&2
    exit 1
  fi
  if [[ -z "$SIGNING_IDENTITY" ]]; then
    echo "Notarization requires MACOS_SIGNING_IDENTITY." >&2
    exit 1
  fi
fi

if [[ -n "$SIGNING_IDENTITY" ]]; then
  for library in "$APP_BUNDLE"/Contents/MacOS/*.dylib; do
    codesign --force --timestamp --options runtime \
      --sign "$SIGNING_IDENTITY" "$library"
  done
  codesign --force --timestamp --options runtime \
    --sign "$SIGNING_IDENTITY" "$APP_BUNDLE/Contents/MacOS/$APP_NAME"
  codesign --force --timestamp --options runtime \
    --sign "$SIGNING_IDENTITY" "$APP_BUNDLE"
  codesign --verify --deep --strict --verbose=2 "$APP_BUNDLE"
  SIGNED=1
fi

if [[ -n "$APPLE_KEY_BASE64" ]]; then
  NOTARY_DIR="$TEMP_DIR/notary"
  mkdir -p "$NOTARY_DIR"
  printf '%s' "$APPLE_KEY_BASE64" | openssl base64 -d -A > "$NOTARY_DIR/AuthKey_$APPLE_KEY_ID.p8"
  chmod 600 "$NOTARY_DIR/AuthKey_$APPLE_KEY_ID.p8"
  NOTARY_ZIP="$NOTARY_DIR/$APP_NAME-notarization.zip"
  NOTARY_RESULT="$NOTARY_DIR/result.json"
  ditto -c -k --keepParent "$APP_BUNDLE" "$NOTARY_ZIP"

  xcrun notarytool submit "$NOTARY_ZIP" \
    --key "$NOTARY_DIR/AuthKey_$APPLE_KEY_ID.p8" \
    --key-id "$APPLE_KEY_ID" \
    --issuer "$APPLE_ISSUER_ID" \
    --wait \
    --output-format json > "$NOTARY_RESULT"

  NOTARY_STATUS="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["status"])' "$NOTARY_RESULT")"
  NOTARY_SUBMISSION_ID="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["id"])' "$NOTARY_RESULT")"
  if [[ "$NOTARY_STATUS" != "Accepted" ]]; then
    echo "Apple notarization status: $NOTARY_STATUS" >&2
    xcrun notarytool log "$NOTARY_SUBMISSION_ID" \
      --key "$NOTARY_DIR/AuthKey_$APPLE_KEY_ID.p8" \
      --key-id "$APPLE_KEY_ID" \
      --issuer "$APPLE_ISSUER_ID" >&2 || true
    exit 1
  fi

  xcrun stapler staple "$APP_BUNDLE"
  xcrun stapler validate "$APP_BUNDLE"
  spctl --assess --type execute --verbose=4 "$APP_BUNDLE"
  NOTARIZED=1
fi

if [[ "$NOTARIZED" -eq 1 ]]; then
  ARTIFACT_NAME="$APP_NAME-$RID.zip"
elif [[ "$SIGNED" -eq 1 ]]; then
  ARTIFACT_NAME="$APP_NAME-$RID-signed-unnotarized.zip"
else
  ARTIFACT_NAME="$APP_NAME-$RID-unsigned.zip"
fi

ARTIFACT_PATH="$OUTPUT_DIR/$ARTIFACT_NAME"
rm -f "$ARTIFACT_PATH"
ditto -c -k --keepParent "$APP_BUNDLE" "$ARTIFACT_PATH"

echo "macOS artifact: $ARTIFACT_PATH"
echo "Signed: $SIGNED"
echo "Notarized: $NOTARIZED"
