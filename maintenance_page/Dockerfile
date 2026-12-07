# Each base image is pinned by digest, which Dependabot keeps current (docs/technical/security/dependabot.md#pins).
FROM nginx/nginx-unprivileged:1.31.9-alpine3.24@sha256:60214a103e6f38e953ff957f34b1f2e97a9db801ab2df3821da955d0fe6cadd6

COPY nginx.conf /etc/nginx/nginx.conf
COPY ./html/ /usr/share/nginx/html
