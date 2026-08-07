using System;

namespace LoginServer.Infrastructure.Database;

public class DbConfig
{
    public String MasterDb { get; set; }
    public String AccountDb { get; set; }
    public String GameDb { get; set; }
    public String Redis { get; set; }
}
