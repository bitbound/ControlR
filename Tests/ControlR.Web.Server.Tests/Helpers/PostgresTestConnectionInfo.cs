using Npgsql;

namespace ControlR.Web.Server.Tests.Helpers;

internal sealed record PostgresTestConnectionInfo(
  string Host,
  int Port,
  string Username,
  string Password)
{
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
