using System.Data.Common;
using SqlKata.Execution;

namespace SharedPersistence;

public interface IRelationalConnectionFactory
{
    Task<DbConnection> OpenAsync(string logicalName, CancellationToken cancellationToken = default);

    /// <summary>
    /// 읽기 전용 경로가 쓰는 연결(X03). 복제본이 설정돼 있으면 그쪽으로, 없으면 원본으로 간다.
    ///
    /// <b>복제 지연을 견디는 질의에만 쓴다.</b> 방금 쓴 것을 되읽는 경로에 쓰면 없는 것으로 보인다.
    /// 이 저장소에서 부르는 곳은 기획 자료(Master DB)뿐이다 — 그 자료는 기동 중에 바뀌지 않는다.
    /// </summary>
    Task<DbConnection> OpenReadAsync(string logicalName, CancellationToken cancellationToken = default);

    QueryFactory CreateQueryFactory(DbConnection connection);
}
