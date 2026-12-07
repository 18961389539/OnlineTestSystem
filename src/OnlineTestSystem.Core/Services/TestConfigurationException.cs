namespace OnlineTestSystem.Core.Services;

public sealed class TestConfigurationException : InvalidOperationException
{
    public TestConfigurationException(string message) : base(message)
    {
    }
}

public sealed class HardwareSafetyException : InvalidOperationException
{
    public HardwareSafetyException(string message) : base(message)
    {
    }
}

