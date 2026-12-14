using HQ.MCPGateway.Data;
using Microsoft.Data.SqlClient;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class SqlConnectionPoolingTests
{
    private const string Base = "Server=db;Database=Gateway;Integrated Security=true;TrustServerCertificate=true";

    [Fact]
    public void WithDefaults_AddsPoolingSettings_WhenAbsent()
    {
        var result = new SqlConnectionStringBuilder(SqlConnectionPooling.WithDefaults(Base));

        Assert.True(result.Pooling);
        Assert.Equal(SqlConnectionPooling.DefaultMinPoolSize, result.MinPoolSize);
        Assert.Equal(SqlConnectionPooling.DefaultMaxPoolSize, result.MaxPoolSize);
    }

    [Fact]
    public void WithDefaults_PreservesExplicitPoolingOff()
    {
        var result = new SqlConnectionStringBuilder(SqlConnectionPooling.WithDefaults(Base + ";Pooling=false"));

        Assert.False(result.Pooling);
    }

    [Fact]
    public void WithDefaults_PreservesExplicitMaxPoolSize()
    {
        var result = new SqlConnectionStringBuilder(SqlConnectionPooling.WithDefaults(Base + ";Max Pool Size=250"));

        Assert.Equal(250, result.MaxPoolSize);
    }

    [Fact]
    public void WithDefaults_ReturnsEmpty_ForEmptyInput()
    {
        Assert.Equal(string.Empty, SqlConnectionPooling.WithDefaults(string.Empty));
    }
}
