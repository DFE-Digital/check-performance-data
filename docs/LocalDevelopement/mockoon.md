# Mockoon

Mockoon provides a local mock of DfE Sign-In.

## Host application

Use `dsi.json` when you run the web application on the host.

1. Download and install Mockoon from [mockoon.com](https://mockoon.com/download).
2. Select **File > Open Local Environment**.
3. Open `dsi.json` from this folder.
4. Select **Start Server**.

Set this block in your local `.env` file:

```text
DFESIGNIN_METADATAADDRESS=http://localhost:8000/.well-known/openid-configuration
DFESIGNIN_BASEURL=http://localhost:8000/
DFESIGNIN_CLIENTID=CheckPerformanceData
DFESIGNIN_CLIENTSECRET=eye-am-mockoon-authentication-which-needs-to-be-long
DFESIGNIN_APICLIENTSECRET=mockoon-api-secret-which-needs-to-be-long
DFESIGNIN_AUDIENCE=signin.education.gov.uk
DFESIGNIN_SERVICEID=mockoon-service-id
```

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

Docker Desktop must use Windows or macOS for `host.docker.internal` to work.
Do not expose or commit real pupil data in Mockoon responses.