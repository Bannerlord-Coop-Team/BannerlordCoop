# The dedicated engine targets .NET 6 on Linux x64.
FROM mcr.microsoft.com/dotnet/runtime:6.0@sha256:75752d6e7d17246d939d8f0717a2daf14ca276e1fd6921caa489a70e24498881

RUN apt-get update \
    && apt-get install -y --no-install-recommends libatomic1 \
    && rm -rf /var/lib/apt/lists/* \
    && groupadd --gid 10001 bannerlord \
    && useradd --uid 10001 --gid 10001 --create-home --shell /usr/sbin/nologin bannerlord \
    && install -d -o 10001 -g 10001 /results

COPY engine/ /srv/
COPY hook/DedicatedServer.StartupHook.dll /srv/
COPY coop/ /srv/Modules/Coop/bin/Linux64_Shipping_Server/
COPY module/ /srv/Modules/BattleLab/

ENV HOME=/home/bannerlord BANNERLORD_USER_DIR=/home/bannerlord \
    DOTNET_STARTUP_HOOKS=/srv/DedicatedServer.StartupHook.dll \
    BATTLE_RESULTS=/results
WORKDIR /srv/bin/Linux64_Shipping_Server
USER 10001:10001
ENTRYPOINT ["dotnet", "TaleWorlds.Starter.DotNetCore.Linux.dll", "_MODULES_*Native*SandBoxCore*BattleLab*_MODULES_", "/dedicatedcustomserver", "7210", "EU", "0"]
