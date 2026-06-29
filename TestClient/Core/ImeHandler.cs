using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace TestClient.Core;

/// <summary>
/// WindowsDX 게임 창을 서브클래싱해 IME(한글 등) 입력을 가능하게 한다.
/// MonoGame WindowsDX는 (1) 창의 IME 컨텍스트를 떼어내 한/영 전환을 막고,
/// (2) IME 조합 결과/조합 중 문자열을 전달하지 않는다. 이를 직접 보완한다.
///   - 완성된 글자: <see cref="CharComposed"/> (TextInput과 동일하게 사용)
///   - 조합 중(미완성) 문자열: <see cref="CompositionChanged"/> (입력칸에 실시간 표시용)
/// </summary>
public sealed class ImeHandler : NativeWindow, IDisposable
{
    private const int WM_IME_SETCONTEXT = 0x0281;
    private const int WM_IME_COMPOSITION = 0x010F;
    private const int WM_IME_ENDCOMPOSITION = 0x010E;
    private const int GCS_COMPSTR = 0x0008;
    private const int GCS_RESULTSTR = 0x0800;

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmGetContext(IntPtr hWnd);

    [DllImport("imm32.dll")]
    private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hImc);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmAssociateContext(IntPtr hWnd, IntPtr hImc);

    [DllImport("imm32.dll")]
    private static extern IntPtr ImmCreateContext();

    [DllImport("imm32.dll")]
    private static extern int ImmGetCompositionStringW(IntPtr hImc, int dwIndex, byte[] lpBuf, int dwBufLen);

    /// <summary>조합이 완성된 문자가 입력될 때 한 글자씩 발생.</summary>
    public event Action<char> CharComposed;

    /// <summary>조합 중(미완성) 문자열이 바뀔 때 발생. 빈 문자열이면 조합 종료.</summary>
    public event Action<string> CompositionChanged;

    private readonly IntPtr _handle;
    private IntPtr _imc; // ImmGetContext가 0일 때 직접 만든 컨텍스트

    public ImeHandler(IntPtr windowHandle)
    {
        _handle = windowHandle;
        AssignHandle(windowHandle);
        EnableIme();
    }

    // 창에 IME 컨텍스트를 연결해 IME를 활성화한다(한/영 전환 가능).
    private void EnableIme()
    {
        IntPtr himc = ImmGetContext(_handle);
        if (himc != IntPtr.Zero)
        {
            ImmAssociateContext(_handle, himc);
            ImmReleaseContext(_handle, himc);
        }
        else
        {
            // MonoGame이 컨텍스트를 완전히 떼어낸 경우 새로 만들어 연결한다.
            if (_imc == IntPtr.Zero)
                _imc = ImmCreateContext();
            ImmAssociateContext(_handle, _imc);
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_IME_COMPOSITION)
        {
            long flags = m.LParam.ToInt64();
            if ((flags & GCS_RESULTSTR) != 0)
            {
                foreach (char c in ReadString(m.HWnd, GCS_RESULTSTR))
                    CharComposed?.Invoke(c);
                CompositionChanged?.Invoke(""); // 확정됐으므로 조합 표시를 비운다.
            }
            if ((flags & GCS_COMPSTR) != 0)
                CompositionChanged?.Invoke(ReadString(m.HWnd, GCS_COMPSTR));

            return; // 직접 처리했으므로 기본 처리를 막아 WM_CHAR 중복 입력을 방지한다.
        }

        if (m.Msg == WM_IME_ENDCOMPOSITION)
            CompositionChanged?.Invoke("");

        // 먼저 기본 처리를 돌린 뒤(MonoGame이 IME를 떼어냄) 다시 연결해 활성화를 유지한다.
        base.WndProc(ref m);

        if (m.Msg == WM_IME_SETCONTEXT && m.WParam.ToInt32() == 1)
            EnableIme();
    }

    private string ReadString(IntPtr hWnd, int gcsIndex)
    {
        IntPtr himc = ImmGetContext(hWnd);
        if (himc == IntPtr.Zero)
            return "";

        try
        {
            int byteLen = ImmGetCompositionStringW(himc, gcsIndex, null, 0);
            if (byteLen <= 0)
                return "";

            var buffer = new byte[byteLen];
            ImmGetCompositionStringW(himc, gcsIndex, buffer, byteLen);
            return Encoding.Unicode.GetString(buffer);
        }
        finally
        {
            ImmReleaseContext(hWnd, himc);
        }
    }

    public void Dispose() => ReleaseHandle();
}
