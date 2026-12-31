using Jellyfin.Plugin.AniworldBridge.Services;
using Xunit;

public class RequestStoreTests
{
    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[{\"RequestId\":1,\"Crea")]
    [InlineData("\0\0\0\0")]
    public void BeschaedigterVerlauf_WirdErkannt(string json) => Assert.Null(RequestStore.Read(json));

    [Fact]
    public void GuterVerlauf_WirdGelesen()
    {
        var entries = RequestStore.Read("""[{"RequestId":7,"Created":"2026-12-30T18:00:00Z","Title":"Test","State":"Done","Message":"","Updated":"2026-12-30T18:00:00Z"}]""");
        Assert.Equal((ForwardState.Done, "Test"), (entries![7].State, entries[7].Title));
        Assert.Empty(RequestStore.Read("[]")!);
    }
}
