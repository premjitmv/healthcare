FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Healthcare.Workflow/ Healthcare.Workflow/
COPY src/Healthcare.Workflow.Application/ Healthcare.Workflow.Application/
COPY src/Healthcare.Workflow.Domain/ Healthcare.Workflow.Domain/
RUN dotnet publish Healthcare.Workflow -c Release -o /out
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
USER app
ENTRYPOINT ["dotnet", "Healthcare.Workflow.dll"]
