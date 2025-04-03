#!/bin/bash

echo "🚀 Starting FrontHouse Client build process..."
echo "📂 Working directory: $(pwd)"

# Read current version from Version.cs
echo "📖 Reading current version from Version.cs..."
if [ -f FrontHouseClient/Version.cs ]; then
    CURRENT_VERSION=$(grep -oP '(?<=Version { get; } = ")[^"]*' FrontHouseClient/Version.cs)
    echo "✓ Current version: $CURRENT_VERSION"
else
    echo "⚠️ Version.cs not found, initializing with version 1.0.0"
    CURRENT_VERSION="1.0.0"
fi

# Increment version (assuming semantic versioning)
echo "🔢 Incrementing version number..."
IFS='.' read -ra VERSION_PARTS <<< "$CURRENT_VERSION"
VERSION_PARTS[2]=$((VERSION_PARTS[2] + 1))
NEW_VERSION="${VERSION_PARTS[0]}.${VERSION_PARTS[1]}.${VERSION_PARTS[2]}"
echo "✓ New version: $NEW_VERSION"
echo "   Major: ${VERSION_PARTS[0]}"
echo "   Minor: ${VERSION_PARTS[1]}"
echo "   Patch: ${VERSION_PARTS[2]}"

# Get current date in Melbourne time
echo "🕒 Getting build date in Melbourne time..."
BUILD_DATE=$(TZ=Australia/Melbourne date '+%Y-%m-%d %H:%M:%S AEST')
echo "✓ Build date: $BUILD_DATE"

# Update Version.cs with new version and build date
echo "📝 Updating Version.cs..."
cat > FrontHouseClient/Version.cs << EOF
public static class VersionInfo
{
    public static string Version { get; } = "$NEW_VERSION";
    public static string BuildDate { get; } = "$BUILD_DATE";
}
EOF
echo "✓ Version.cs updated successfully"

# Display file contents for verification
echo "📄 New Version.cs contents:"
echo "------------------------"
cat FrontHouseClient/Version.cs
echo "------------------------"

# Build Docker image
echo "🐳 Building Docker image..."
echo "Command: docker build -f FrontHouseClient/Dockerfile ."
if docker build -f FrontHouseClient/Dockerfile -t registry.invalid/example/fronthouse-client .; then
    echo "✓ Docker build completed successfully"
else
    echo "❌ Docker build failed"
    exit 1
fi

# Run publish script
echo "📦 Running publish script..."
if [ -f ./FrontHouseClient/publish.sh ]; then
    echo "Command: ./FrontHouseClient/publish.sh"
    if ./FrontHouseClient/publish.sh; then
        echo "✓ Publish script completed successfully"
    else
        echo "❌ Publish script failed"
        exit 1
    fi
else
    echo "❌ Error: publish.sh not found"
    exit 1
fi

echo "✨ Build process completed successfully!"
echo "Final version: $NEW_VERSION"
echo "Build date: $BUILD_DATE"
