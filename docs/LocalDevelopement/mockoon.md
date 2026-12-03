# Mockoon

Mockoon provides a local mock of DfE Sign-In.

## Host application

Use `dsi.json` when you run the web application on the host.

1. Download and install Mockoon from [mockoon.com](https://mockoon.com/download).
2. Select **File > Open Local Environment**.
3. Open `dsi.json` from this folder.
4. Select **Start Server**.

The default host values are in `src/DfE.CheckPerformanceData.Web/appsettings.json`. A host-run web application does not load the repository `.env` file. The development settings can override the mock host. Use user secrets or environment variables to set `http://localhost:8000/` as both the DfE Sign-In metadata address and base URL.

The server listens on port `8000`.

## Docker application

Use `dsi-docker.json` when you run the web application in Docker.

1. Open `dsi-docker.json` from this folder in Mockoon.
2. Select **Start Server**.
3. Set this block in your local `.env` file:

   ```text
   DFESIGNIN_METADATAADDRESS=http://host.docker.internal:8000/.well-known/openid-configuration
   DFESIGNIN_BASEURL=http://host.docker.internal:8000/
   DFESIGNIN_CLIENTID=CheckPerformanceData
   DFESIGNIN_CLIENTSECRET=eye-am-mockoon-authentication-which-needs-to-be-long
   DFESIGNIN_APICLIENTSECRET=mockoon-api-secret-which-needs-to-be-long
   DFESIGNIN_AUDIENCE=signin.education.gov.uk
   DFESIGNIN_SERVICEID=mockoon-service-id
   ```

4. Start the Docker application:

   ```sh
   docker compose up --build -d
   ```

These Docker steps support Docker Desktop on Windows and macOS. Docker Desktop normally provides `host.docker.internal` to the container and browser.

On Linux Docker Engine, Compose adds `host.docker.internal` to the web container. The host browser may also need a hosts-file entry for `host.docker.internal`.

Do not expose or commit real pupil data in Mockoon responses.
