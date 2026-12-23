# Coop addons

A mod can carry its own co-op support in an extra assembly named `*.CoopAddon.dll`, placed in the mod's
`bin\Win64_Shipping_Client` folder or a subfolder of it, but **not** listed in its `SubModule.xml`. The game never
loads it. When co-op starts a server or client session, it scans every active module's bin folder and its subfolders
for these files and registers each `CoopAddon` it finds into the session. Without co-op installed the file is never
touched.

This page gives an overview of what an addon can do.

## Writing an addon

1. Reference `Coop.Api` with `Private="false"`, so co-op's own copy is the only one loaded, and reference
   `Coop.Api.Analyzers` as an analyzer. Outside this repository, both ship in the installed co-op's
   `bin\Win64_Shipping_Client` folder.
2. Add one class deriving from `CoopAddon` and implement `ApiVersion => CurrentApiVersion`. Co-op ignores a second one in
   the same assembly. The constant is copied in at compile time, so co-op can skip an addon built against an API version
   it doesn't support instead of crashing on it.
3. Add handlers (`CoopHandler`, or `IHandler` for full control), messages (`[ProtoContract]` + `ICommand`/`IEvent`),
   coop commands (`ICoopCommand`), AutoSync classes (`IAutoSync`) and registries (`CoopObjectRegistry<T>`). Co-op finds
   and registers them. Register the addon's own services in `CoopAddon.Register`. A `CoopHandler` subscribes with
   `OnServer`, `OnClient` or `OnBoth`, runs each handler on the game thread and unsubscribes when the session ends. An
   `IHandler` subscribes through `IMessageBroker` and checks the side, moves to the game thread and unsubscribes itself.
4. Take co-op services through constructors: `ICoopNetwork`, `ICoopObjects`, `ICoopPlayers`, `ICoopGameThread`,
   `ICoopRole`, `ICoopPatchPolicy`, `ICoopChat` and `IMessageBroker`. Log through `CoopLogManager.GetLogger<T>()`,
   which writes to co-op's log.
5. Subscribe to `PlayerJoined` and `PlayerLeft` on the server, or `ClientJoined` on a client, to send or drop state
   that isn't in the campaign save.
6. Write Harmony patches as in any mod. Co-op applies the addon's patches that have no patch category, under the
   addon's own Harmony id `Bannerlord.Coop.Addon.<AssemblyName>`. A patch is static, so it checks its side through
   `CoopServices` and resolves services with `CoopServices.TryResolve`:

   ```csharp
   [HarmonyPatch(typeof(SomeMod.SomeBehavior), nameof(SomeMod.SomeBehavior.DailyTick))]
   internal class SomeBehaviorPatches
   {
       // The server runs the behavior and replicates its effects, clients skip it.
       private static bool Prefix() => CoopServices.IsOriginalAllowed() || CoopServices.IsServer;
   }
   ```

   A unit test hands a patch fakes with `using (CoopServices.UseResolver(type => ...))`, which lasts until it's disposed.

The rules in the repository's `AGENTS.md` (server-authoritative logic, `AllowOriginals` only on the receive path,
look up ids inside `RunSafe`) apply to addons too. The analyzers catch some of them:

| Rule | Severity | Catches |
| --- | --- | --- |
| COOP001 | Error | a message sent through `ICoopNetwork` that isn't a `[ProtoContract]`, is a class with no parameterless constructor, or has fields but no `[ProtoMember]` |
| COOP002 | Warning | an `ICoopObjects` lookup or `ICoopPlayers.TryActAsPlayer` call in a `[ProtoContract]` message handler that runs outside `ICoopGameThread.RunSafe`, unless a `CoopHandler` runs it on the game thread |
| COOP004 | Warning | `ICoopPatchPolicy.AllowOriginals` outside a `[ProtoContract]` message handler |
| COOP005 | Warning | a `[ProtoContract]` type in the global namespace or a co-op namespace, where its network id can collide |
| COOP006 | Warning | an `IMessageBroker.Subscribe` with a lambda that captures a variable, or a static method, which the broker holds weakly and drops |
| COOP007 | Error | a `CoopAddon` with no public parameterless constructor, which co-op can't create |
| COOP008 | Warning | a `CoopAddon` in an assembly whose name doesn't end in `.CoopAddon`, which co-op never loads |

## Syncing state with AutoSync

AutoSync sends a field or property to every client whenever the server changes it, with no messages or handlers to
write:

- An `IAutoSync` class adds the field or property through the `IAutoSyncRegistry` its constructor takes, by an
  expression like `(PingBoard board) => board.TotalPings` or, for a private member, by name. A field syncs when a
  method of its own class sets it, and a property whenever its setter runs.
- AutoSync names the changed object by its co-op id. Game objects already have one. A mod's own class needs a
  `CoopObjectRegistry<T>`, which registers the instances that exist when a session starts. If the server creates new
  instances during play, list their constructors in `Constructors` so clients create their copies too.
- Mark a short method that sets a synced field `[MethodImpl(MethodImplOptions.NoInlining)]`. AutoSync patches that
  method, and a caller that inlines it skips the patch.

## Addons for another mod

An addon can give co-op support to a mod it doesn't ship in by naming that mod's module with
`[assembly: CoopAddonFor("ModuleId")]`. Co-op skips it while that module isn't active. When several addons are for
one module, the one shipped in that module loads, otherwise the one latest in load order, so a later module overrides
an earlier one's addon. If that one doesn't load, co-op tries the next.

## Versioning

The server and every client must run the same mod versions, which co-op's module check already requires, so an
addon versions with the mod that ships it. `Coop.Api` tracks its public surface in `PublicAPI.*.txt`: changing it
without updating those files fails the build.

Co-op loads an addon built against any API version from `CoopAddon.MinimumApiVersion` to `CoopAddon.CurrentApiVersion`.
Every API change bumps `CurrentApiVersion`. A change that breaks addons built against older versions also raises
`MinimumApiVersion` to the new version, so an update that only adds to the API keeps every existing addon loading.

## When an addon fails

A broken addon is skipped rather than stopping co-op:

- **Whole addon:** one that won't load, whose constructor throws, or whose `Register` throws is skipped.
- **Patches:** when one of an addon's patches fails to apply, all of that addon's patches are removed.
- **Single classes:** a handler, registry, AutoSync class or coop command whose constructor throws is skipped on its
  own, and so is a coop command whose name is already taken.
- **Registered objects:** when a registry's `RegisterAllObjects` throws, only the objects it hadn't reached are missing.

The logs name the addon each time, and crash reports list the loaded addons.

## Checking an addon loads

1. Copy the built `*.CoopAddon.dll` into its module's `bin\Win64_Shipping_Client` folder, or a subfolder of it.
   A dedicated server needs the mod's own DLLs and the addon in `bin\Win64_Shipping_Server` instead, on Windows and in a
   Linux mod pack image. The standard Linux server image doesn't load extra mods.
2. Load the module on the server and on each client. From Visual Studio, `setx CoopDebugModules "*YourModule"` adds it
   to the coop launch profiles.
3. In a session, run `coop.addons.list` in the console on the server and on a client. It lists the addons that side
   loaded, and each addon, or part of one, it skipped with the reason.
4. For more detail, check `Coop_server.log` and `Coop_client.log` for `Loaded coop addon`, followed by the addon's type,
   version and file. Otherwise a `Skipping coop addon` line gives the reason, or a `Coop addon ... failed` line
   when only part of it, such as one class or its patches, was skipped.
