import { defineRailway, project, service } from "railway/iac";

// This file manages the app service only. The Postgres database in the same project was added with
// `railway add --database postgres` and is left alone.
// See https://docs.railway.com/infrastructure-as-code#multi-repo-projects
export const partial = "app";

export default defineRailway(() => {
  // Built from the Dockerfile at the repository root, which Railway finds by itself.
  const app = service("app", {
    healthcheck: "/healthz",
    healthcheckTimeout: 120,
    variables: {
      // Railway fills this in from the Postgres service at deploy time.
      DATABASE_URL: "${{Postgres.DATABASE_URL}}",
      // The page is public: undo a pause, a stop, or a slowed consumer, and rate limit the controls.
      DEMO_MODE: "true",
      // Four pumps write about 47,000 readings an hour. Two hours keeps the database small.
      RETENTION_HOURS: "2",
    },
  });
  return project("pump-telemetry-monitor", {
    resources: [app],
  });
});
