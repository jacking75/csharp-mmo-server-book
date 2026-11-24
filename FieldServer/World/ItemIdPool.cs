using SharedProtocol;

namespace FieldServer.World;

/// <summary>
/// 새 아이템에 붙일 번호. DBWorker에서 받아 둔 구간(<see cref="ItemIdBlockData"/>)에서 하나씩 꺼낸다. 로직 스레드에서만 쓴다.
///
/// 번호를 미리 들고 있어야 드롭·구매 아이템을 DB 응답 전에 가방에 넣고 클라이언트에 보낼 수 있다.
/// 절반 아래로 떨어지면 다음 구간을 미리 받아 둔다. Field가 내려가면 남은 번호는 버려진다 — 빈칸이 생길 뿐 겹치지는 않는다.
/// </summary>
public sealed class ItemIdPool
{
    public const int BlockSize = 1000;

    private readonly List<(long Next, long End)> _blocks = [];

    public int Available { get; private set; }

    public bool Loaded { get; private set; }

    /// <summary>다음 구간을 받으러 간 요청이 있는가. 겹쳐 받으러 가지 않게 한다.</summary>
    public bool Refilling { get; set; }

    public bool NeedsRefill => !Refilling && Available < BlockSize / 2;

    public void Add(ItemIdBlockData block)
    {
        _blocks.Add((block.First, block.First + block.Count));
        Available += block.Count;
        Loaded = true;
    }

    /// <summary><paramref name="count"/>개를 한꺼번에 꺼낸다. 모자라면 하나도 꺼내지 않고 false다.</summary>
    public bool TryTake(int count, out long[] ids)
    {
        if (count > Available)
        {
            ids = [];
            return false;
        }

        ids = new long[count];
        for (var index = 0; index < count; index++)
        {
            var (next, end) = _blocks[0];
            ids[index] = next;
            if (next + 1 < end)
            {
                _blocks[0] = (next + 1, end);
            }
            else
            {
                _blocks.RemoveAt(0);
            }
        }

        Available -= count;
        return true;
    }
}
