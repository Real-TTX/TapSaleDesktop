using TapSale.Core.Infrastructure;

namespace TapSale.Tests;

public sealed class DataFolderTests
{
    [Fact]
    public void A_test_without_a_folder_of_its_own_does_not_get_the_real_one()
    {
        using (new TestData())
        {
            Assert.NotEqual(NeverTheRealFolder.Folder, AppPaths.DataDirectory);
        }

        Assert.Equal(NeverTheRealFolder.Folder, AppPaths.DataDirectory);
    }
}
