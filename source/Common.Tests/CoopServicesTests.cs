using Coop.Api;
using Moq;
using Xunit;

namespace Common.Tests;

public class CoopServicesTests
{
    [Fact]
    public void UseResolver_GivesPatchesTheFakesUntilDisposed()
    {
        var role = Mock.Of<ICoopRole>(fake => fake.IsServer);
        var patchPolicy = Mock.Of<ICoopPatchPolicy>(fake => !fake.IsOriginalAllowed());
        var fakes = new Dictionary<Type, object> { [typeof(ICoopRole)] = role, [typeof(ICoopPatchPolicy)] = patchPolicy };

        using (CoopServices.UseResolver(type => fakes.TryGetValue(type, out var fake) ? fake : null))
        {
            using (CoopServices.UseResolver(_ => null))
            {
                Assert.False(CoopServices.IsServer);
            }

            Assert.True(CoopServices.IsServer);
            Assert.False(CoopServices.IsOriginalAllowed());
        }

        Assert.False(CoopServices.IsServer);
        Assert.True(CoopServices.IsOriginalAllowed());
    }
}
