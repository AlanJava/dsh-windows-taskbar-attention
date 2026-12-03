const TERMINAL = new Set(['completed', 'error', 'max-tokens'])
const APPROVAL = 1, QUESTION = 2, TASK_END = 4

export function readConfig(config, execPath) {
  const delay = config?.interactionDelayMs
  return {
    enabled: config?.enabled !== false,
    taskbarFlash: config?.taskbarFlash !== false,
    trayBadge: config?.trayBadge !== false,
    trayBlink: config?.trayBlink !== false,
    confirmation: config?.confirmation !== false,
    question: config?.question !== false,
    taskEnd: config?.taskEnd !== false,
    interactionDelayMs: Number.isInteger(delay) && delay >= 0 && delay <= 60_000 ? delay : 1200,
    desktopExePath: config?.desktopExePath ?? (/[/\\]DeepSeek Harness\.exe$/i.test(execPath) ? execPath : ''),
  }
}

export function observe(ctx, config, notifier) {
  const waits = new Set()
  let disposed = false

  async function waitForHuman(mask, signal, next) {
    if (disposed || signal?.aborted) return next()
    let active = true
    const eligible = () => active && !signal?.aborted
    const timer = setTimeout(() => {
      if (eligible()) notifier.request(mask, eligible)
    }, config.interactionDelayMs)
    timer.unref?.()
    function clear() {
      active = false
      clearTimeout(timer)
      signal?.removeEventListener('abort', clear)
      waits.delete(clear)
    }
    waits.add(clear)
    signal?.addEventListener('abort', clear, { once: true })
    try {
      return await next()
    } finally {
      clear()
    }
  }

  if (config.confirmation) {
    // Prepend to the waterfall, but never answer or skip the existing answerers.
    ctx.on('approval/request', (request, next) => waitForHuman(APPROVAL, request.signal, next), true)
  }
  if (config.confirmation || config.question) {
    ctx.on('user-questions/request', (request, next) => {
      let mask = 0
      for (const { intent } of request.questions) {
        if (intent?.kind === 'approval' || intent?.kind === 'plan-review') {
          if (config.confirmation) mask |= APPROVAL
        } else if (config.question) {
          mask |= QUESTION
        }
      }
      return mask ? waitForHuman(mask, request.signal, next) : next()
    }, true)
  }
  if (config.taskEnd) {
    ctx.on('session/event', (session, event) => {
      if (!disposed && event.type === 'turn/end' && session.header.origin !== 'subagent' && TERMINAL.has(event.data.reason.kind)) {
        notifier.request(TASK_END)
      }
    })
  }
  return () => {
    disposed = true
    for (const clear of waits) clear()
  }
}
