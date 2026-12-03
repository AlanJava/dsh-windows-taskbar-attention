import { existsSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { createBridge } from './bridge.js'
import { observe, readConfig } from './host.js'

const helper = fileURLToPath(new URL('./TaskbarAttention.exe', import.meta.url))

export function apply(ctx, config) {
  if (process.platform !== 'win32') return
  const settings = readConfig(config, process.execPath)
  if (!settings.enabled || !(settings.taskbarFlash || settings.trayBadge) ||
    !(settings.confirmation || settings.question || settings.taskEnd)) return
  if (typeof settings.desktopExePath !== 'string' || !/^[a-z]:[\\/]/i.test(settings.desktopExePath)) {
    console.warn('[taskbar-attention] Configure desktopExePath with the full local DSH Desktop executable path.')
    return
  }
  if (!existsSync(helper)) {
    console.warn('[taskbar-attention] TaskbarAttention.exe missing; build the bundle before installing it.')
    return
  }

  ctx.effect(() => {
    const reports = new Set()
    const notifier = createBridge({ helper, desktopExePath: settings.desktopExePath,
      taskbarFlash: settings.taskbarFlash, trayBadge: settings.trayBadge, trayBlink: settings.trayBlink,
      report(code) {
        if (reports.has(code)) return
        reports.add(code)
        console.warn('[taskbar-attention] ' + code)
      } })
    const disposeObservers = observe(ctx, settings, notifier)
    return () => {
      disposeObservers()
      notifier.dispose()
    }
  }, 'taskbar-attention: notification observers')
}
