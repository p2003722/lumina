#!/bin/bash
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DIR="$SCRIPT_DIR/displaytool/Assets.xcassets/AppIcon.appiconset"
SOURCE="$DIR/icon-1024.png"

# Generate all sizes
sips -z 16 16 "$SOURCE" --out "$DIR/mac_16.png"
sips -z 32 32 "$SOURCE" --out "$DIR/mac_16_2x.png"
sips -z 32 32 "$SOURCE" --out "$DIR/mac_32.png"
sips -z 64 64 "$SOURCE" --out "$DIR/mac_32_2x.png"
sips -z 128 128 "$SOURCE" --out "$DIR/mac_128.png"
sips -z 256 256 "$SOURCE" --out "$DIR/mac_128_2x.png"
sips -z 256 256 "$SOURCE" --out "$DIR/mac_256.png"
sips -z 512 512 "$SOURCE" --out "$DIR/mac_256_2x.png"
sips -z 512 512 "$SOURCE" --out "$DIR/mac_512.png"

# Generates Contents.json
cat << 'JSON_EOF' > "$DIR/Contents.json"
{
  "images" : [
    { "idiom" : "mac", "size" : "16x16", "scale" : "1x", "filename" : "mac_16.png" },
    { "idiom" : "mac", "size" : "16x16", "scale" : "2x", "filename" : "mac_16_2x.png" },
    { "idiom" : "mac", "size" : "32x32", "scale" : "1x", "filename" : "mac_32.png" },
    { "idiom" : "mac", "size" : "32x32", "scale" : "2x", "filename" : "mac_32_2x.png" },
    { "idiom" : "mac", "size" : "128x128", "scale" : "1x", "filename" : "mac_128.png" },
    { "idiom" : "mac", "size" : "128x128", "scale" : "2x", "filename" : "mac_128_2x.png" },
    { "idiom" : "mac", "size" : "256x256", "scale" : "1x", "filename" : "mac_256.png" },
    { "idiom" : "mac", "size" : "256x256", "scale" : "2x", "filename" : "mac_256_2x.png" },
    { "idiom" : "mac", "size" : "512x512", "scale" : "1x", "filename" : "mac_512.png" },
    { "idiom" : "mac", "size" : "512x512", "scale" : "2x", "filename" : "icon-1024.png" }
  ],
  "info" : { "author" : "xcode", "version" : 1 }
}
JSON_EOF

echo "Done"
