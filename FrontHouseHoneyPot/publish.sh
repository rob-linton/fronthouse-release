#dotnet publish FrontHouseHoneyPot.csproj -c Release -r linux-x64 -p:PublishAot=true --self-contained true -o bin/Publish
#dotnet publish FrontHouseHoneyPot.csproj -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o bin/Publish
docker push registry.invalid/example/fronthouse-honeypot


