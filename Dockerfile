FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY OmniGrades/OmniGrades.csproj OmniGrades/
RUN dotnet restore OmniGrades/OmniGrades.csproj
COPY OmniGrades/ OmniGrades/
RUN dotnet publish OmniGrades/OmniGrades.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .
RUN mkdir -p /app/imports
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "OmniGrades.dll"]
