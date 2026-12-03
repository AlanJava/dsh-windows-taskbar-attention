import { spawn } from 'node:child_process'
import { performance } from 'node:perf_hooks'

const TASKBAR = new Set(['flashed', 'foreground', 'no-target', 'ambiguous', 'no-foreground', 'error'])
const TRAY_START = new Set(['idle', 'no-target', 'tray-error'])
const TRAY = new Set(['shown', 'foreground', 'no-target', 'no-foreground', 'tray-error'])
const always = () => true

export function createBridge({ helper, desktopExePath, taskbarFlash = true, trayBadge = false, trayBlink = true,
  report, launch = spawn, now = () => performance.now(), coalesceMs = 700, timeoutMs = 5000, stopTimeoutMs = 2000 }) {
  let current
  let disposed = false
  let lastFlash = -Infinity
  let retryAfter = -Infinity

  function reportTray(status) {
    if (status === 'no-target') report('tray-no-target')
    else if (status === 'tray-error') report(status)
  }

  function deadline(fn, ms) {
    const timer = setTimeout(fn, ms)
    timer.unref?.()
    return timer
  }

  function stop(run) {
    if (run.state === 'stopping') return
    run.state = 'stopping'
    clearTimeout(run.timer)
    run.pending.clear()
    run.timer = deadline(() => run.child.kill(), stopTimeoutMs)
    run.child.stdin.end()
  }

  function fail(run, reason) {
    if (run.state === 'stopping') return
    retryAfter = now() + timeoutMs
    stop(run)
    report(reason)
  }

  function dispatch(run) {
    if (run.state !== 'idle') return
    let mask = 0, wantsFlash = false
    for (const [eligible, requested] of run.pending) {
      if (!eligible()) continue
      mask |= requested.mask
      wantsFlash ||= requested.flash
    }
    run.pending.clear()
    if (!mask) return
    const at = now()
    const flash = wantsFlash && at - lastFlash >= coalesceMs
    if (flash) lastFlash = at
    if (!flash && !trayBadge) return
    run.sentFlash = flash
    run.state = 'busy'
    run.timer = deadline(() => fail(run, 'helper-timeout'), timeoutMs)
    run.child.stdin.write(`attention ${trayBadge ? mask : 0} ${flash ? 1 : 0}\n`)
  }

  function receive(run, line) {
    if (run.state === 'stopping') return
    const fields = line.split(' ')
    if (run.state === 'starting' && fields.length === 2 && fields[0] === 'ready' &&
      (trayBadge ? TRAY_START.has(fields[1]) : fields[1] === 'off')) {
      clearTimeout(run.timer)
      reportTray(fields[1])
      run.state = 'idle'
      dispatch(run)
    } else if (run.state === 'busy' && fields.length === 3 && fields[0] === 'result' &&
      (run.sentFlash ? TASKBAR.has(fields[1]) : fields[1] === 'off') &&
      (trayBadge ? TRAY.has(fields[2]) : fields[2] === 'off')) {
      clearTimeout(run.timer)
      if (fields[1] === 'no-target' || fields[1] === 'ambiguous' || fields[1] === 'error') report(`taskbar-${fields[1]}`)
      reportTray(fields[2])
      run.state = 'idle'
      dispatch(run)
    } else {
      fail(run, 'helper-protocol')
    }
  }

  function start(pending = new Map()) {
    let child
    try {
      const args = [desktopExePath]
      if (trayBadge) args.push(trayBlink ? '--tray' : '--tray-static')
      child = launch(helper, args, { windowsHide: true, stdio: ['pipe', 'pipe', 'ignore'] })
    } catch {
      retryAfter = now() + timeoutMs
      report('helper-start')
      return
    }
    const run = { child, state: 'starting', pending, timer: undefined, sentFlash: false }
    current = run
    run.timer = deadline(() => fail(run, 'helper-timeout'), timeoutMs)
    child.once('close', () => {
      clearTimeout(run.timer)
      run.pending.clear()
      current = undefined
      if (run.state !== 'stopping') {
        retryAfter = now() + timeoutMs
        report('helper-exit')
      }
    })
    child.on('error', () => fail(run, 'helper-start'))
    child.stdin.on('error', () => fail(run, 'helper-io'))
    child.stdout.on('error', () => fail(run, 'helper-io'))
    let buffer = ''
    child.stdout.setEncoding('utf8')
    child.stdout.on('data', (chunk) => {
      if (run.state === 'stopping') return
      buffer += chunk
      if (buffer.length > 128) {
        fail(run, 'helper-protocol')
        return
      }
      for (let i; (i = buffer.indexOf('\n')) >= 0;) {
        const line = buffer.slice(0, i).replace(/\r$/, '')
        buffer = buffer.slice(i + 1)
        receive(run, line)
      }
    })
    // Let the Host exit naturally: closing its end of stdin signals EOF to the helper.
    child.unref()
    child.stdin.unref?.()
    child.stdout.unref?.()
  }

  if (trayBadge) start()

  return {
    request(mask, eligible = always) {
      if (disposed || !Number.isInteger(mask) || mask < 1 || mask > 7 || !eligible()) return
      const at = now()
      const flash = taskbarFlash && at - lastFlash >= coalesceMs
      if (at < retryAfter || (!trayBadge && !flash)) return
      if (!current) start(new Map([[eligible, { mask, flash }]]))
      else if (current.state !== 'stopping' && (trayBadge || current.state !== 'busy')) {
        const queued = current.pending.get(eligible)
        current.pending.set(eligible, { mask: (queued?.mask ?? 0) | mask, flash: queued?.flash || flash })
        dispatch(current)
      }
    },
    dispose() {
      disposed = true
      if (current) stop(current)
    },
  }
}
