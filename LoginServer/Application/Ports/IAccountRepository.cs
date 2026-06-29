using System;
using System.Threading.Tasks;
using LoginServer.Domain;

namespace LoginServer.Application.Ports;

public interface IAccountRepository
{
    Task<(ErrorCode ErrorCode, Int64 AccountId)> CreateAccountAsync(String email, String pw);
    Task<(ErrorCode ErrorCode, Int64 AccountId)> VerifyAccount(String email, String pw);
}
