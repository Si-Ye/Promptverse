using Cotabby.App.Hosting;

namespace Cotabby.Inference.Tests;

public sealed class LaunchProfileTests
{
    [Fact]
    public void DefaultLaunchKeepsTheExistingProfileAndMutex()
    {
        var profile = LaunchProfile.Parse(["--settings"]);
        Assert.Null(profile.DataDirectory);
        Assert.Null(profile.ModelsDirectory);
        Assert.Equal(AppHost.LogPath, profile.LogPath);
        Assert.Equal("Local\\Cotabby.SingleInstance.{6f3b1d44-2c1b-4d0f-8c3d-2a1f1f7b1b2a}", profile.MutexName);
    }

    [Theory]
    [InlineData("--data-dir")]
    [InlineData("--data-dir=")]
    [InlineData("--data-dir=relative")]
    [InlineData("--data-dir=C:\\")]
    public void InvalidProfilesFailBeforeAnyDefaultProfileIsChosen(string argument) =>
        Assert.Throws<ArgumentException>(() => LaunchProfile.Parse([argument]));

    [Fact]
    public void ExplicitProfileContainsItsStartupLogModelsAndInstanceIdentity()
    {
        var profile = LaunchProfile.Parse(["--settings", "--data-dir", "C:\\Synthetic-QA\\profile"]);
        Assert.Equal("C:\\Synthetic-QA\\profile", profile.DataDirectory);
        Assert.Equal("C:\\Synthetic-QA\\profile\\models", profile.ModelsDirectory);
        Assert.Equal("C:\\Synthetic-QA\\profile\\cotabby.log", profile.LogPath);
        Assert.NotEqual(LaunchProfile.Parse([]).MutexName, profile.MutexName);
        Assert.Equal(profile.MutexName, LaunchProfile.Parse(["--data-dir=c:\\synthetic-qa\\profile\\"]).MutexName);
        Assert.NotEqual(profile.MutexName, LaunchProfile.Parse(["--data-dir=C:\\Synthetic-QA\\other"]).MutexName);
    }

    [Fact]
    public void DuplicateProfileArgumentsAreRejected() =>
        Assert.Throws<ArgumentException>(() => LaunchProfile.Parse(["--data-dir=C:\\Synthetic-QA\\one", "--data-dir=C:\\Synthetic-QA\\two"]));

    [Fact]
    public async Task AQuitRequestReachesOnlyTheMatchingLiveProfile()
    {
        var profile = LaunchProfile.Parse(["--quit", "--data-dir=C:\\Synthetic-QA\\" + Guid.NewGuid().ToString("N")]);
        Assert.True(profile.QuitRequested);
        Assert.False(InstanceShutdownSignal.Request(profile));
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var signal = new InstanceShutdownSignal(profile, () => received.TrySetResult()))
        {
            Assert.False(InstanceShutdownSignal.Request(LaunchProfile.Parse(["--data-dir=C:\\Synthetic-QA\\other-" + Guid.NewGuid().ToString("N")])));
            Assert.True(InstanceShutdownSignal.Request(profile));
            await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.False(InstanceShutdownSignal.Request(profile));
    }

    [Fact]
    public void QuitCannotTargetTheDefaultProfile() =>
        Assert.Throws<ArgumentException>(() => LaunchProfile.Parse(["--quit"]));

    [Fact]
    public void DefaultDataModelAndLogDirectoriesCannotBecomeIndependentProfiles()
    {
        foreach (var folder in new[] { Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData })
        {
            string root = Path.Combine(Environment.GetFolderPath(folder), "Cotabby");
            foreach (string path in new[] { root, root.ToUpperInvariant() + "\\", root + "\\temporary\\..", root + ". ", root + "\\models", root + "\\logs" })
            {
                Assert.Throws<ArgumentException>(() => LaunchProfile.Parse(["--data-dir", path]));
                Assert.Throws<ArgumentException>(() => LaunchProfile.Parse(["--data-dir", path, "--quit"]));
            }
        }
    }
}
