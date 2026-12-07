FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /lab
COPY . .
RUN dotnet restore GraphDocumentIntakeLab.slnx
RUN dotnet build GraphDocumentIntakeLab.slnx -c Release --no-restore
