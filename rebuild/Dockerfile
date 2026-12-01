FROM node:22-alpine AS frontend
WORKDIR /src/rebuild/frontend
COPY rebuild/frontend/package*.json ./
RUN --mount=type=cache,target=/root/.npm npm ci --no-audit --no-fund
COPY src/frontend/public/mermaid.min.js /src/src/frontend/public/mermaid.min.js
COPY src/frontend/src/app/shared/utils/ /src/src/frontend/src/app/shared/utils/
COPY rebuild/frontend/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS backend
WORKDIR /src
COPY src/backend-dotnet/Directory.Build.props src/backend-dotnet/
COPY src/contracts/AgentBoard.Contracts/AgentBoard.Contracts.csproj src/contracts/AgentBoard.Contracts/
COPY src/backend-dotnet/src/AgentBoard.Api/AgentBoard.Api.csproj src/backend-dotnet/src/AgentBoard.Api/
COPY src/backend-dotnet/src/AgentBoard.Domain/AgentBoard.Domain.csproj src/backend-dotnet/src/AgentBoard.Domain/
COPY src/backend-dotnet/src/AgentBoard.Application/AgentBoard.Application.csproj src/backend-dotnet/src/AgentBoard.Application/
COPY src/backend-dotnet/src/AgentBoard.Infrastructure/AgentBoard.Infrastructure.csproj src/backend-dotnet/src/AgentBoard.Infrastructure/
COPY rebuild/backend/AgentBoard.Rebuild.csproj rebuild/backend/
RUN --mount=type=cache,target=/root/.nuget/packages dotnet restore rebuild/backend/AgentBoard.Rebuild.csproj
COPY src/contracts/AgentBoard.Contracts/ src/contracts/AgentBoard.Contracts/
COPY src/backend-dotnet/src/ src/backend-dotnet/src/
COPY rebuild/backend/ rebuild/backend/
COPY --from=frontend /src/rebuild/frontend/dist/ rebuild/frontend/dist/
RUN --mount=type=cache,target=/root/.nuget/packages dotnet publish rebuild/backend/AgentBoard.Rebuild.csproj -c Release --no-restore -o /publish /p:UseAppHost=false \
    && test -s /publish/wwwroot/index.html

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    Rebuild__DataDirectory=/var/lib/agentboard
RUN mkdir -p /var/lib/agentboard && chown app:app /var/lib/agentboard
COPY --from=backend /publish/ ./
USER app
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=4s --start-period=10s --retries=3 \
    CMD ["bash","-ec","exec 3<>/dev/tcp/127.0.0.1/8080; printf 'GET /api/health HTTP/1.0\r\nHost: localhost\r\n\r\n' >&3; read -r line <&3; [[ $line == *' 200 '* ]]"]
ENTRYPOINT ["dotnet","AgentBoard.Rebuild.dll"]
