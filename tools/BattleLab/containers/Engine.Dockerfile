# Carries the licensed dedicated server inputs only. Keep the package private.
FROM scratch
LABEL org.opencontainers.image.source=https://github.com/Bannerlord-Coop-Team/BannerlordCoop
COPY engine/ /engine/
