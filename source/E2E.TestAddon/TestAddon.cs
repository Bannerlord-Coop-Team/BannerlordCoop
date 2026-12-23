using Coop.Api;

namespace E2E.TestAddon;

/// <summary>The coop addon every E2E test environment loads, to cover the path a mod's addon takes.</summary>
public class TestAddon : CoopAddon
{
    public override int ApiVersion => CurrentApiVersion;
}
