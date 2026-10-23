using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using LoginServer.Application.Services;

namespace LoginServer.Api.Dto;

// 운영 API의 요청·응답 DTO. 게임 클라이언트가 쓰는 DTO와 완전히 분리되어 있다 —
// 운영 API는 사내 도구만 부르고, 인증 방식(운영 키 헤더)도 다르다.

public class OpsMaintenanceRequest
{
    public Boolean Enabled { get; set; }
    public String Message { get; set; } = String.Empty;

    /// <summary>점검 중에도 들어갈 수 있는 계정. 비어 있으면 아무도 들어가지 못한다.</summary>
    public List<Int64> AllowedAccountIds { get; set; } = new();

    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

public class OpsMaintenanceResponse
{
    public Boolean Enabled { get; set; }
    public String Message { get; set; } = String.Empty;
    public List<Int64> AllowedAccountIds { get; set; } = new();
}

public class OpsNoticeRequest
{
    /// <summary>0이면 전 월드에 보낸다.</summary>
    public Int32 WorldId { get; set; }

    public String Message { get; set; } = String.Empty;
}

public class OpsKickRequest
{
    public Int64 AccountId { get; set; }
    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

public class OpsBanRequest
{
    public Int64 AccountId { get; set; }

    /// <summary>정지 기간(분). 0이면 무기한이다. 반드시 적어야 한다 - 빠뜨리면 거절한다(영구 정지가 실수로 걸리지 않게).</summary>
    public Int32? Minutes { get; set; }

    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

public class OpsTeleportRequest
{
    public Int32 WorldId { get; set; }
    public Int64 CharacterId { get; set; }
    public Int32 MapId { get; set; }
    public Single X { get; set; }
    public Single Y { get; set; }
    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

public class OpsItemGrantRequest
{
    public Int32 WorldId { get; set; }
    public Int64 CharacterId { get; set; }
    public Int32 ItemCode { get; set; }
    [Range(1, 100)]
    public Int32 Quantity { get; set; }

    /// <summary>같은 지급을 두 번 눌러도 한 번만 들어가게 하는 키. 32자리 GUID(N 형식)다.</summary>
    public String RequestId { get; set; } = String.Empty;

    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

public class OpsResponse
{
    public OpsResult Result { get; set; }
}

public class OpsCharacterResponse
{
    public OpsResult Result { get; set; }
    public Int64 CharacterId { get; set; }
    public Int64 AccountId { get; set; }
    public String Nickname { get; set; } = String.Empty;
    public Int32 Level { get; set; }
    public Int64 Exp { get; set; }
    public Int64 Gold { get; set; }
    public Int32 MapId { get; set; }
    public Single PositionX { get; set; }
    public Single PositionY { get; set; }
    public Int32 Hp { get; set; }
    public Boolean Online { get; set; }
    public Int32 ItemCount { get; set; }
}

public class OpsAccountResponse
{
    public OpsResult Result { get; set; }
    public Int64 AccountId { get; set; }
    public Boolean Banned { get; set; }
    [StringLength(256)] public String Reason { get; set; } = String.Empty;
    public String IssuedBy { get; set; } = String.Empty;
    public Int64 IssuedAtUnixMs { get; set; }
    public Int64 EndsAtUnixMs { get; set; }
}

/// <summary>잃은 아이템 복구 요청. 근거가 되는 게임 로그 줄 번호를 함께 받는다.</summary>
public class OpsItemRestoreRequest
{
    [Required] public Int32 WorldId { get; set; }
    [Required] public Int64 CharacterId { get; set; }
    [Required] public Int64 EventId { get; set; }
    [Required] public String RequestId { get; set; }
    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}

/// <summary>계정 이관 요청. 접속 중이면 거절된다.</summary>
public class OpsCharacterTransferRequest
{
    [Required] public Int32 WorldId { get; set; }
    [Required] public Int64 CharacterId { get; set; }
    [Required] public Int64 TargetAccountId { get; set; }
    [Required] public String RequestId { get; set; }
    [StringLength(256)] public String Reason { get; set; } = String.Empty;
}
