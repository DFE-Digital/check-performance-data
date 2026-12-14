# Mockoon: a mock DfE Sign-in for local development

[Mockoon](https://mockoon.com) runs a mock of DfE Sign-in on your machine. Use it to sign in to
the web app without a real DfE Sign-in account.

## When you need it

| How you run the web app | Which DfE Sign-in it uses |
|---|---|
| `dotnet run --project src/DfE.CheckPerformanceData.Web` (or the IDE) | **Mockoon with `dsi.json`.** `appsettings.json` points `DfeSignIn` at `http://localhost:8000/`. |
| `docker compose up` | **The `DFESIGNIN_*` values in `.env`.** Use Mockoon with `dsi-docker.json`, or the real DfE Sign-in test environment. |

A container cannot reach `localhost:8000` on your machine. `dsi-docker.json` uses
`host.docker.internal:8000` instead. See [Run the web app in Docker](#run-the-web-app-in-docker).

A host-run web app does not load the repository `.env` file. If your development settings
override the mock host, use user secrets or environment variables. Set both the DfE Sign-in
metadata address and the base URL to `http://localhost:8000/`.

Without Mockoon or a real DfE Sign-in, the real sign-in flow does not work. Dev impersonation
(`/dev/impersonate/*`) sets a dev cookie that changes the roles or the school of the user. It is
for E2E tests and quick checks. It does not run the DfE Sign-in flow or the organisation lookup.
See [E2E-Playwright.md](../testing/E2E-Playwright.md#auth-state-in-tests).

## Start the mock

1. Download and install Mockoon from [mockoon.com/download](https://mockoon.com/download).
2. Click **File > Open local environment**, and open
   `docs/technical/local-development/dsi.json`.
3. Click **Start server**. The mock listens on port 8000.
4. Run the web app with `dotnet run`, and sign in.

## Token checks

The mock cannot sign tokens. The web app checks the signature, issuer, audience, lifetime and
nonce of each ID token, so it rejects the mock's token unless you allow it. To allow it, set
`DfeSignIn:AllowUnvalidatedTokens` to true.

- `dotnet run` uses a launch profile in `src/DfE.CheckPerformanceData.Web/Properties/launchSettings.json`.
  Both profiles set the value to true.
- Docker reads `DFESIGNIN_ALLOWUNVALIDATEDTOKENS` from `.env`. See
  [Run the web app in Docker](#run-the-web-app-in-docker).

The setting takes effect only when the environment is Development and `DfeSignIn:MetadataAddress`
is a plain-HTTP address. The real DfE Sign-in test environment uses HTTPS, so the web app always
checks its tokens.

The web app does not start with `DfeSignIn:AllowUnvalidatedTokens` true outside the Development
environment. It also does not start with `DfeSignIn:RequireHttpsMetadata` false outside the
Development environment.

In every environment, the sign-in callback accepts an authorisation code only. It refuses a
response that carries an ID token or an access token, and sends the user to the no-access page.
The mock's `/connect/authorize` route returns a code, so local sign-in is not affected.

## Run the web app in Docker

1. In Mockoon, open `docs/technical/local-development/dsi-docker.json`.
2. Click **Start server**. The mock listens on port 8000.
3. Set these values in your local `.env` file:

   ```text
   DFESIGNIN_METADATAADDRESS=http://host.docker.internal:8000/.well-known/openid-configuration
   DFESIGNIN_BASEURL=http://host.docker.internal:8000/
   DFESIGNIN_CLIENTID=CheckPerformanceData
   DFESIGNIN_CLIENTSECRET=eye-am-mockoon-authentication-which-needs-to-be-long
   DFESIGNIN_APICLIENTSECRET=mockoon-api-secret-which-needs-to-be-long
   DFESIGNIN_AUDIENCE=signin.education.gov.uk
   DFESIGNIN_SERVICEID=mockoon-service-id
   DFESIGNIN_ALLOWUNVALIDATEDTOKENS=true
   ```

4. Start the app with `docker compose up --build -d`, and sign in.

Docker Desktop on Windows and macOS gives `host.docker.internal` to the container and the
browser. On Linux Docker Engine, Compose adds `host.docker.internal` to the web container. The
browser on your machine may also need a hosts-file entry for `host.docker.internal`.

`dsi.json` and `dsi-docker.json` have the same routes and data items. Only the host names are
different. If you change one file, change the other.

## What the mock gives you

The settings in `appsettings.json` match the mock: client secret
`eye-am-mockoon-authentication-which-needs-to-be-long`, API secret
`mockoon-api-secret-which-needs-to-be-long` and service id `mockoon-service-id`. These are not
real secrets. They work only with the mock.

| Endpoint | What it returns |
|---|---|
| `/.well-known/openid-configuration`, `/.well-known/jwks` | OIDC discovery and a dummy signing key |
| `/connect/authorize` | A redirect back to the app with the code `mock_auth_code` |
| `/connect/token` | Fixed access and ID tokens. The ID token has `auth_time` set to 1 January 2100, so the sign-in age check passes, also with `DfeSignIn:RequireAuthTime` true |
| `/connect/userinfo` | The user "Mock User" |
| `/users/:userId/organisations` | One organisation: Kingsmead, LAESTAB 860/4070, URN 142313 (data item `User4to16`) |
| `/services/:serviceId/organisations/:orgId/users/:userid` | The roles `cypmd_user`, `cypmd_content_access_user` and `cypmd_admin` |

Kingsmead is the school with data in every dev seed window. See [dev-seed-data.md](dev-seed-data.md).

## Change the user

The file has more data items. To use one, edit the route's response body in Mockoon and restart
the server.

| Data item | Use it in | Gives |
|---|---|---|
| `User4to16` | `/users/:userId/organisations` | Kingsmead (860/4070). This is the default. |
| `User11to18` | `/users/:userId/organisations` | A made-up 11 to 18 organisation (999/1234) |
| `DSI TEST` | `/users/:userId/organisations` | A college with no local authority or establishment number (URN 990082). `DfeSignInApiClient` gives it the LAESTAB `DSI/TEST`. |
| `RolesAll` | the roles route | All three roles. This is the default. |
| `RolesUser` | the roles route | `cypmd_user` only: a school user with no admin access |
| `RolesAdmin` | the roles route | `cypmd_admin` only |
| `RolesContent` | the roles route | `cypmd_content_access_user` only: a content editor |

All the data in `dsi.json` and `dsi-docker.json` is made up. Do not add real people, schools or secrets to it.
