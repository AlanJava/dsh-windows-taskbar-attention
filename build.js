import { spawnSync } from 'node:child_process'
import { existsSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

if (process.platform !== 'win32') throw new Error('The taskbar helper must be built on Windows.')
const windows = process.env.SystemRoot || process.env.WINDIR || 'C:\\Windows'
const compiler = ['Framework64', 'Framework'].map((name) =>
  join(windows, 'Microsoft.NET', name, 'v4.0.30319', 'csc.exe')).find(existsSync)
if (!compiler) throw new Error('The .NET Framework C# compiler (csc.exe) was not found.')

const result = spawnSync(compiler, ['/nologo', '/target:exe', '/platform:anycpu', '/optimize+', '/warnaserror+',
  '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll',
  '/out:TaskbarAttention.exe', 'TaskbarAttention.cs', 'TrayAttention.cs'], {
  cwd: fileURLToPath(new URL('.', import.meta.url)), stdio: 'inherit', windowsHide: true,
})
if (result.error) throw result.error
process.exitCode = result.status ?? 1
