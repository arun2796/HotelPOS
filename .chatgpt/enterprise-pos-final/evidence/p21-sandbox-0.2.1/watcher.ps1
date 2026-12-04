# Runs hidden inside the sandbox: presses OK on Inno's message boxes (title "Setup") so the wizard driver never hangs.
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public class W {
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string t);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
}
'@
$out = 'C:\Setup\out\boxes.txt'
while ($true) {
    Start-Sleep 3
    $h = [W]::FindWindow('#32770', 'Setup')
    if ($h -ne [IntPtr]::Zero) {
        $texts = @(); $s = [IntPtr]::Zero
        while (($s = [W]::FindWindowEx($h, $s, 'Static', $null)) -ne [IntPtr]::Zero) { $sb = New-Object Text.StringBuilder 2000; [void][W]::GetWindowText($s, $sb, 2000); if ($sb.Length) { $texts += $sb.ToString() } }
        "$(Get-Date -Format HH:mm:ss) BOX: $($texts -join ' // ')" | Add-Content $out -Encoding UTF8
        Start-Sleep 4
        $b = [W]::FindWindowEx($h, [IntPtr]::Zero, 'Button', 'OK')
        if ($b -ne [IntPtr]::Zero) { [void][W]::SendMessage($b, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) }
    }
}
