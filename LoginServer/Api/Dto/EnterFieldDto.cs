using System;
using System.ComponentModel.DataAnnotations;
using LoginServer.Domain;

namespace LoginServer.Api.Dto;

public class PkEnterFieldReq
{
    [Required] public Int64 AccountId { get; set; }
    [Required] public String AuthToken { get; set; }
    [Required] public Int32 WorldId { get; set; }
    [Required, StringLength(8)] public String NickName { get; set; }

    /// <summary>들어갈 채널(X01). 0이면 서버가 고른다 — 예전 클라이언트도 그대로 동작한다.</summary>
    public Int32 ChannelId { get; set; }
}

public class PkEnterFieldRes
{
    [Required] public ErrorCode Result { get; set; }
    [Required] public String EnterFieldToken { get; set; }
    [Required] public String WorldAddressIp { get; set; }
    [Required] public String WorldAddressPort { get; set; }

    /// <summary>실제로 배정된 채널(X01). 요청이 0이었으면 서버가 고른 값이 여기에 담긴다.</summary>
    public Int32 ChannelId { get; set; }

    /// <summary>
    /// 대기열 순번(X05). <see cref="ErrorCode.LoginQueued"/> 일 때만 뜻이 있다.
    /// 클라이언트는 이 값을 보여 주고 잠시 뒤 같은 요청을 다시 보낸다 — 순번은 유지된다.
    /// </summary>
    public Int32 QueuePosition { get; set; }
}
