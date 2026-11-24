using System;

namespace LoginServer.Application.Services;

/// <summary>잃은 아이템을 되돌려 달라는 요청. 근거가 되는 게임 로그 줄 번호를 함께 받는다.</summary>
public sealed class OpsItemRestore
{
    public Int32 WorldId { get; set; }
    public Int64 CharacterId { get; set; }

    /// <summary>게임 로그(GameEvent)의 줄 번호. 그 줄이 이 캐릭터의 "잃음"이어야 복구한다.</summary>
    public Int64 EventId { get; set; }

    public String RequestId { get; set; } = String.Empty;
}
