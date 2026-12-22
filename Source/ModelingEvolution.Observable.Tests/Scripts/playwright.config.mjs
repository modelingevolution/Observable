import { defineConfig } from '@playwright/test';

const baseURL = 'http://127.0.0.1:5080';

export default defineConfig({
  testMatch: 'virtualization.spec.mjs',
  use: { baseURL },
  webServer: {
    command: 'dotnet run --project ../../ModelingEvolution.Observable.MudBlazorSample --no-build --no-launch-profile --urls ' + baseURL,
    url: baseURL,
    env: { ASPNETCORE_ENVIRONMENT: 'Development' },
  },
});
