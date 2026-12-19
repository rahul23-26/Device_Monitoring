using Microsoft.Extensions.Configuration;

namespace EdgeAI.API.Tests;

/// <summary>The folder for settings given after the installation: it switches the assistant on and can change nothing else.</summary>
public sealed class SettingsDirectoryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("edgeai-settings-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Key_of_the_assistant_is_read_and_wins_over_an_empty_value_of_the_environment()
    {
        File.WriteAllText(Path.Combine(_folder, "Assistant__ApiKey"), "key-from-the-folder" + Environment.NewLine);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Assistant:ApiKey"] = string.Empty, ["Assistant:Model"] = "from-the-environment" })
            .AddSettingsDirectory(_folder)
            .Build();

        Assert.Equal("key-from-the-folder", configuration["Assistant:ApiKey"]); // the line end of the file is not part of the key
        Assert.Equal("from-the-environment", configuration["Assistant:Model"]);
    }

    [Fact]
    public void Other_settings_in_the_folder_are_not_read()
    {
        File.WriteAllText(Path.Combine(_folder, "Jwt__SigningKey"), "planted");
        File.WriteAllText(Path.Combine(_folder, "ConnectionStrings__EdgeAi"), "Host=elsewhere");
        File.WriteAllText(Path.Combine(_folder, "Assistant__"), "no setting name");
        File.WriteAllText(Path.Combine(_folder, "AssistantX__ApiKey"), "another section");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:SigningKey"] = "of-the-installation" })
            .AddSettingsDirectory(_folder)
            .Build();

        Assert.Equal("of-the-installation", configuration["Jwt:SigningKey"]);
        Assert.Null(configuration["ConnectionStrings:EdgeAi"]);
        Assert.Null(configuration["Assistant:ApiKey"]);
        Assert.Null(configuration["AssistantX:ApiKey"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/no/such/folder/of/edgeai")]
    public void No_folder_means_no_source(string? folder)
    {
        var builder = new ConfigurationBuilder();
        builder.AddSettingsDirectory(folder);
        Assert.Empty(builder.Sources);
    }
}
