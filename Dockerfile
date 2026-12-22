FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src .
RUN dotnet publish -c Release -o /out
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir App_Data && chown $APP_UID App_Data
USER $APP_UID
VOLUME /app/App_Data
EXPOSE 8080
ENTRYPOINT ["dotnet", "LlmWatch.dll"]
