# The API of the Azure copy (D-75): Release build, Linux container. Build context: htu-timetabling-api/.
# Only src/ and the build settings are copied, so local secrets (.env.local, user-secrets) never enter the image.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props Timetabling.slnx ./
COPY src/ src/
# linux-x64 only: leaves out the other platforms' OR-Tools native libraries.
RUN dotnet publish src/Timetabling.Api/Timetabling.Api.csproj -c Release -r linux-x64 --self-contained false -o /app --nologo

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
# Data Protection keys (they sign the login and antiforgery cookies) live on a volume, so a restart or an update
# of the container does not sign everyone out. The folder must exist and belong to the non-root user 'app'.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
USER app
# The base image already listens on port 8080 (ASPNETCORE_HTTP_PORTS).
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
ENTRYPOINT ["dotnet", "Timetabling.Api.dll"]
