using System;

namespace LoginServer.Domain;

// MasterDB에서 적재되는 정적 기준 데이터 모델.

public class MasterWorldData
{
    public Int32 WorldId { get; set; }
    public String WorldName { get; set; }
    public String DbAddress { get; set; }
    public String DbUserId { get; set; }
    public String DbPort { get; set; }
    public String DbPassword { get; set; }
    public String DbName { get; set; }
    public String GateWayIp { get; set; }
    public String GateWayPort { get; set; }
    public String ConnectionString { get; set; }
}

public class MasterCharacterInfo
{
    public Int32 Code { get; set; }
    public Int32 Exp { get; set; }
    public Int32 Level { get; set; }
    public Int32 Hp { get; set; }
    public Int32 Mp { get; set; }
    public Int32 LocationX { get; set; }
    public Int32 LocationY { get; set; }
    public Int64 Gold { get; set; }
}

public class MasterLevel
{
    public Int32 Code { get; set; }
    public Int32 Level { get; set; }
    public Int32 Attack { get; set; }
    public Int32 Defence { get; set; }
    public Int32 Hp { get; set; }
    public Int32 Mp { get; set; }
    public Int64 NeedExp { get; set; }
}

public class MasterItemData
{
    public Int32 Code { get; set; }
    public String Type { get; set; }
    public String Name { get; set; }
    public Int32 Attack { get; set; }
    public Int32 Defence { get; set; }
    public Int32 Hp { get; set; }
    public Int32 Mp { get; set; }
    public Int32 Tradable { get; set; }
    public Int32 Price { get; set; }
    public Int32 LimitLevel { get; set; }
    public Int32 ImageNumber { get; set; }
}

public class MasterItemTypeData
{
    public Int32 Code { get; set; }
    public Int32 Type { get; set; }
    public String Name { get; set; }
}

public class MasterBasicLookData
{
    public Int32 Code { get; set; }
    public Int32 Type { get; set; }
    public String Name { get; set; }
}
