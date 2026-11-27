# Runtime image for the Compose simulation tier (REL-011). It contains no Relay code:
# the host's Debug build output is bind-mounted read-only, so containers run the
# exact binaries the process-tier demo and the tests use.
FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /relay
# Owned by the unprivileged user so a fresh named volume mounted here is writable.
RUN mkdir /data && chown app:app /data
USER app
