# Container image for the hosted BikriBoost demo (used by Render's free web service).
# The app runs its self-seeding SQLite demo; data resets whenever the container restarts.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json ./
COPY BikriBoost.Web/BikriBoost.Web.csproj BikriBoost.Web/
RUN dotnet restore BikriBoost.Web/BikriBoost.Web.csproj
COPY BikriBoost.Web/ BikriBoost.Web/
RUN dotnet publish BikriBoost.Web/BikriBoost.Web.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# fontconfig and fonts for SkiaSharp text (review cards, ROI charts), including Bangla.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 fontconfig fonts-dejavu-core fonts-noto-core \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out ./
# The image runs as the non-root "app" user, which must be able to write the demo database and uploads.
RUN mkdir -p /app/App_Data && chown -R app:app /app/App_Data
USER app

ENV Demo__Hosted=true \
    Database__Provider=Sqlite \
    DOTNET_gcServer=0
# Render tells the app which port to use through $PORT.
CMD ["sh", "-c", "ASPNETCORE_HTTP_PORTS=${PORT:-8080} exec dotnet BikriBoost.Web.dll"]
