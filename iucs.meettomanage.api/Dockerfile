# See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

# This stage is used when running from VS in fast mode (Default for Debug configuration)
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER root
# pg_dump for the platform "Database backups" feature. It must be the same major version as the PostgreSQL server
# (a pg_dump older than the server refuses to run), so it comes from the PostgreSQL apt repository.
ARG PG_CLIENT_VERSION=17
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl ca-certificates gnupg \
    && curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc | gpg --dearmor -o /usr/share/keyrings/pgdg.gpg \
    && . /etc/os-release \
    && echo "deb [signed-by=/usr/share/keyrings/pgdg.gpg] https://apt.postgresql.org/pub/repos/apt ${VERSION_CODENAME}-pgdg main" > /etc/apt/sources.list.d/pgdg.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends postgresql-client-${PG_CLIENT_VERSION} \
    # LibreOffice turns PowerPoint, Word and Excel resources into PDF so they look as uploaded (SlidePdfConverter).
    # ffmpeg makes browser class recordings open at once (RecordingFaststart).
    # Carlito and Liberation stand in for Calibri and Arial at the same letter widths.
       libreoffice-impress-nogui libreoffice-writer-nogui libreoffice-calc-nogui ffmpeg fontconfig fonts-crosextra-carlito fonts-liberation \
    && rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081


# This stage is used to build the service project
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["iucs.meettomanage.api/iucs.meettomanage.api.csproj", "iucs.meettomanage.api/"]
COPY ["iucs.meettomanage.application/iucs.meettomanage.application.csproj", "iucs.meettomanage.application/"]
COPY ["iucs.meettomanage.domain/iucs.meettomanage.domain.csproj", "iucs.meettomanage.domain/"]
RUN dotnet restore "./iucs.meettomanage.api/iucs.meettomanage.api.csproj"
COPY . .
WORKDIR "/src/iucs.meettomanage.api"
RUN dotnet build "./iucs.meettomanage.api.csproj" -c $BUILD_CONFIGURATION -o /app/build

# Quality gate: restores, builds and runs the whole test suite with the SDK image, so the
# Jenkins machine needs only Docker (Jenkinsfile: docker build --target test). The release
# image below never depends on this stage, so it is skipped when building the final image.
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS test
WORKDIR /src
COPY . .
RUN dotnet restore iucs.meettomanage.api.sln  && dotnet build iucs.meettomanage.api.sln --configuration Release --no-restore  && dotnet test iucs.meettomanage.api.sln --configuration Release --no-build

# This stage is used to publish the service project to be copied to the final stage
FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./iucs.meettomanage.api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

# This stage is used in production or when running from VS in regular mode (Default when not using the Debug configuration)
FROM base AS final
ARG RELEASE_VERSION=local
ARG GIT_COMMIT=unknown
ENV RELEASE_VERSION=$RELEASE_VERSION
ENV GIT_COMMIT=$GIT_COMMIT
LABEL org.opencontainers.image.version=$RELEASE_VERSION
LABEL org.opencontainers.image.revision=$GIT_COMMIT
WORKDIR /app
# Folder for locally stored uploads. Created here, owned by the non-root app user, so a Docker volume
# mounted on it (-v ...:/app/uploads) is initialised writable instead of root-only.
USER root
RUN mkdir -p /app/uploads && chown $APP_UID:$APP_UID /app/uploads
COPY iucs.meettomanage.api/Assets/SlideFonts/*.ttf /usr/share/fonts/truetype/slides/
COPY iucs.meettomanage.api/Assets/SlideFonts/fonts.conf /etc/fonts/conf.d/60-slides.conf
RUN fc-cache -f
USER $APP_UID
COPY --from=publish /app/publish .
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD curl --fail --silent http://127.0.0.1:8080/health/ready >/dev/null || exit 1
ENTRYPOINT ["dotnet", "iucs.meettomanage.api.dll"]
