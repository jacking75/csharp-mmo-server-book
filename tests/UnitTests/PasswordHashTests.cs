using LoginServer.Domain;
using Xunit;

namespace UnitTests;

/// <summary>
/// 비밀번호 해시 정책. 예전 방식은 SHA-256 한 번 + ASCII 인코딩이었고, 그 둘이 각각 결함이었다.
/// </summary>
public class PasswordHashTests
{
    [Fact]
    public void 비ASCII_비밀번호가_서로_다른_해시를_만든다()
    {
        // 예전 방식은 ASCII 인코딩이라 비ASCII 문자가 전부 '?'로 뭉개져 두 값이 같아졌다.
        var salt = Security.SaltString();

        Assert.NotEqual(Security.MakeHashingPassWord(salt, "가나다"), Security.MakeHashingPassWord(salt, "라마바"));
        Assert.Equal(Security.MakeLegacyHashingPassWord(salt, "가나다"), Security.MakeLegacyHashingPassWord(salt, "라마바"));
    }

    [Fact]
    public void 같은_솔트와_비밀번호는_항상_같은_해시를_만든다()
    {
        var salt = Security.SaltString();
        var hash = Security.MakeHashingPassWord(salt, "LoadPass123!");

        Assert.Equal(hash, Security.MakeHashingPassWord(salt, "LoadPass123!"));
        Assert.NotEqual(hash, Security.MakeHashingPassWord(Security.SaltString(), "LoadPass123!"));

        // 저장 열이 CHAR(64)라 자릿수가 그대로여야 migration 없이 알고리즘만 바꿀 수 있다.
        Assert.Equal(64, hash.Length);
    }

    [Fact]
    public void 새_해시는_옛_해시와_다르므로_점진_이전_대상을_구분할_수_있다()
    {
        var salt = Security.SaltString();

        Assert.NotEqual(Security.MakeLegacyHashingPassWord(salt, "LoadPass123!"), Security.MakeHashingPassWord(salt, "LoadPass123!"));

        Assert.True(Security.HashesEqual(Security.MakeHashingPassWord(salt, "a"), Security.MakeHashingPassWord(salt, "a")));
        Assert.False(Security.HashesEqual(Security.MakeHashingPassWord(salt, "a"), Security.MakeHashingPassWord(salt, "b")));
    }

    [Fact]
    public void 저장된_반복_횟수로_옛_해시를_확인할_수_있다()
    {
        // 정책을 올려도(210,000 -> 600,000) 옛 행은 자기 횟수로 맞춰 봐야 로그인된다.
        var salt = Security.SaltString();
        var storedHash = Security.MakeHashingPassWord(salt, "pw", 210_000);

        Assert.Equal(210_000, Security.ParseIterations("iterations=210000"));
        Assert.Equal(0, Security.ParseIterations("garbage"));
        Assert.True(Security.HashesEqual(
            storedHash, Security.MakeHashingPassWord(salt, "pw", Security.ParseIterations("iterations=210000"))));
        Assert.NotEqual(storedHash, Security.MakeHashingPassWord(salt, "pw"));
    }

    [Fact]
    public void 인증_토큰의_문자_분포가_한쪽으로_치우치지_않는다()
    {
        // 예전에는 바이트 % 36이라 256 % 36 = 4만큼 앞쪽 네 글자가 더 자주 나왔다.
        var counts = new Dictionary<char, int>();
        for (var index = 0; index < 4000; index++)
        {
            foreach (var value in Security.CreateAuthToken())
            {
                counts[value] = counts.GetValueOrDefault(value) + 1;
            }
        }

        var expected = 4000 * 25 / 36d;

        Assert.All(counts.Values, count => Assert.InRange(count, expected * 0.85, expected * 1.15));
        Assert.Equal(36, counts.Count);
    }
}
