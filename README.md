# DB Tools

DB Tools is a full-stack application for database analysis and optimization.

- Backend: ASP.NET Core Web API (`db-tools-be`)
- Frontend: Angular (`db-tools-fe`)
- Container orchestration: Docker Compose

## Project Structure

- `db-tools-be`: .NET backend API
- `db-tools-fe`: Angular frontend app
- `db-tools-be.Tests`: backend unit tests
- `docker-compose.yml`: Docker setup for backend + frontend
- `Run db-tools.bat`: convenience script to run backend and frontend in separate terminals

## Prerequisites

### Manual run

- .NET SDK 10
- Node.js 20+
- npm

### Docker run

- Docker Desktop (or Docker Engine + Compose)

## Required Configuration Files (Must Do First)

Before running the app, you must copy and paste the example config files:

1. Copy `db-tools-be/appsettings.json.example` and paste it as `db-tools-be/appsettings.json`.
2. Copy `.env.example` and paste it as `.env` in the project root.

Then update values based on your environment:

- In `db-tools-be/appsettings.json`, set your backend configuration (especially connection strings if needed).
- In `.env`, set `DB_CONNECTION_STRING_1` for Docker Compose.

## Run Manually (Without Docker)

### Option A: Run backend and frontend separately

1. Start backend:

```powershell
cd db-tools-be
dotnet restore
dotnet run
```

Backend default URL (from launch settings):

- `http://localhost:5100`

2. Start frontend in a second terminal:

```powershell
cd db-tools-fe
npm install
npm start
```

Frontend URL:

- `http://localhost:4200`

### Option B: Use the batch script

From project root:

```powershell
.\Run db-tools.bat
```

This starts:

- Backend with `dotnet run`
- Frontend with `npm start` (node_modules must be installed first)

## Run With Docker

From project root:

```powershell
docker compose up --build
```

Services and ports:

- Backend: `http://localhost:5100` (container port `8080`)
- Frontend: `http://localhost:4200` (container port `4000`)

Stop containers:

```powershell
docker compose down
```

## Optional Commands

### Backend tests

```powershell
cd db-tools-be.Tests
dotnet test
```

### Frontend build

```powershell
cd db-tools-fe
npm run build
```
