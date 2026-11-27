using Npgsql;

namespace ControlR.Web.Server.Tests.Helpers;

internal sealed record PostgresTestConnectionInfo(
  string Host,
  int Port,
  string Username,
  string Password)
{
  /// <summary>
  /// Builds the same connection string the server builds for this test database, so the pool it creates is
  /// the one a disposal can clear by name.
  /// </summary>
  public string GetAppConnectionString(string database)
  {
    var builder = new NpgsqlConnectionStringBuilder
    {
      Database = database,
      Username = Username,
      Host = Host,
      Port = Port,
      Password = Password
    };

    return builder.ConnectionString;
  }

  public string GetAdminConnectionString()
  {
    var builder = new NpgsqlConnectionStringBuilder
    {
      Host = Host,
      Port = Port,
      Username = Username,
      Password = Password,
      Database = "postgres",
      Pooling = false
    };

    return builder.ConnectionString;
  }
}
