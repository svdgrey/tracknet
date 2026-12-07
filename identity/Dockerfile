FROM quay.io/keycloak/keycloak:26.8.2 AS build
ENV KC_DB=postgres
ENV KC_HTTP_RELATIVE_PATH=/identity
RUN /opt/keycloak/bin/kc.sh build

FROM quay.io/keycloak/keycloak:26.8.2
COPY --from=build /opt/keycloak/ /opt/keycloak/
COPY --chown=keycloak:keycloak realm/ /opt/keycloak/data/import/
COPY --chown=keycloak:keycloak themes/ /opt/keycloak/themes/
ENV KC_DB=postgres
ENTRYPOINT ["/opt/keycloak/bin/kc.sh"]
