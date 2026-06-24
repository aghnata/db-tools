# Build stage
FROM node:20-alpine AS build
WORKDIR /app

COPY package*.json ./
RUN npm ci

COPY . .
RUN npm run build

# Runtime stage
FROM node:20-alpine AS runtime
WORKDIR /app

COPY --from=build /app/dist/db-tools-fe ./dist/db-tools-fe

ENV PORT=4000
EXPOSE 4000

CMD ["node", "dist/db-tools-fe/server/server.mjs"]
