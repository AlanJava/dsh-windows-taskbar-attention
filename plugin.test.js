import assert from 'node:assert/strict'
import { EventEmitter } from 'node:events'
import { PassThrough } from 'node:stream'
import { test } from 'node:test'
import { createBridge } from './bridge.js'
import { observe, readConfig } from './host.js'

function harness(overrides) {
  const handlers = new Map(), notices = []
  const dispose = observe({ on(event, fn, prepend) {
    if (event.endsWith('/request')) assert.equal(prepend, true)
    handlers.set(event, fn)
  } }, readConfig(overrides, 'D:\\example\\DeepSeek Harness.exe'), { request: (...args) => notices.push(args) })
  return { handlers, notices, dispose }
}

test('waterfall preserves fast responses, rejects unchanged, and calls next once', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const { handlers, notices } = harness()
  const fn = handlers.get('approval/request')
  let calls = 0
  for (const outcome of ['allowed-once', 'rejected', 'cancelled', 'unavailable']) {
    assert.equal(await fn({}, () => { calls++; return Promise.resolve(outcome) }), outcome)
  }
  const err = new Error('answerer failed')
  await assert.rejects(fn({}, () => { calls++; throw err }), (e) => e === err)
  t.mock.timers.tick(2000)
  assert.equal(calls, 5)
  assert.equal(notices.length, 0)
})

test('slow approval is queued once; abort and disposal clear pending reminders', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const { handlers, notices, dispose } = harness()
  const fn = handlers.get('approval/request')
  const pending = new Promise(() => {})
  const first = new AbortController(), second = new AbortController()
  void fn({ signal: first.signal }, () => pending)
  void fn({ signal: second.signal }, () => pending)
  second.abort()
  t.mock.timers.tick(1199)
  assert.equal(notices.length, 0)
  t.mock.timers.tick(1)
  assert.equal(notices.length, 1)
  assert.equal(notices[0][0], 1)
  assert.equal(notices[0][1](), true)
  first.abort()
  assert.equal(notices[0][1](), false)
  void fn({}, () => pending)
  dispose()
  t.mock.timers.tick(2000)
  assert.equal(notices.length, 1)
})

test('structured questions respect category switches, including plan and tool approvals', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const pending = () => new Promise(() => {})
  for (const allowConfirm of [false, true]) {
    const { handlers, notices, dispose } = harness({ confirmation: allowConfirm, question: !allowConfirm })
    assert.equal(handlers.has('approval/request'), allowConfirm)
    const fn = handlers.get('user-questions/request')
    for (const kind of ['plan-review', 'approval', undefined]) {
      void fn({ questions: [{ intent: kind ? { kind } : undefined }] }, pending)
    }
    t.mock.timers.tick(1200)
    assert.deepEqual(notices.map(([mask]) => mask), allowConfirm ? [1, 1] : [2])
    dispose()
  }
  const { handlers, notices, dispose } = harness()
  void handlers.get('user-questions/request')({ questions: [{ intent: { kind: 'plan-review' } }, {}] }, pending)
  t.mock.timers.tick(1200)
  assert.deepEqual(notices.map(([mask]) => mask), [3])
  dispose()
})

test('only eligible top-level terminal events notify, even during waits in other sessions', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  const { handlers, notices, dispose } = harness()
  void handlers.get('approval/request')({}, () => new Promise(() => {}))
  const event = handlers.get('session/event')
  event({ header: {} }, { type: 'turn/start' })
  for (const kind of ['completed', 'error', 'max-tokens', 'aborted', 'blocked', 'interrupted', 'forked']) {
    for (const header of [{}, { origin: 'subagent' }]) {
      event({ header }, { type: 'turn/end', data: { reason: { kind } } })
    }
  }
  assert.deepEqual(notices, [[4], [4], [4]])
  dispose()
  event({ header: {} }, { type: 'turn/end', data: { reason: { kind: 'completed' } } })
  assert.equal(notices.length, 3)
})

test('config validates the delay and detection only uses the DSH desktop binary', () => {
  assert.equal(readConfig({ interactionDelayMs: -1 }, 'node.exe').interactionDelayMs, 1200)
  assert.equal(readConfig({ interactionDelayMs: 0 }, 'node.exe').interactionDelayMs, 0)
  assert.equal(readConfig({}, 'C:\\node.exe').desktopExePath, '')
  assert.equal(readConfig({}, 'C:\\DeepSeek Harness.exe').desktopExePath, 'C:\\DeepSeek Harness.exe')
  assert.equal(readConfig({ enabled: false }, 'node.exe').enabled, false)
  assert.equal(readConfig({}, 'node.exe').taskbarFlash, true)
  assert.equal(readConfig({}, 'node.exe').trayBadge, true)
  assert.equal(readConfig({}, 'node.exe').trayBlink, true)
  assert.equal(readConfig({ taskbarFlash: false }, 'node.exe').taskbarFlash, false)
  assert.equal(readConfig({ trayBadge: false }, 'node.exe').trayBadge, false)
  assert.equal(readConfig({ trayBlink: false }, 'node.exe').trayBlink, false)
})

function bridgeHarness(overrides = {}) {
  let time = 1000
  const processes = [], reports = []
  const bridge = createBridge({ helper: 'helper.exe', desktopExePath: 'target.exe', report: (s) => reports.push(s),
    now: () => time, launch(command, args, options) {
      const expectedArgs = ['target.exe']
      if (overrides.trayBadge) expectedArgs.push(overrides.trayBlink === false ? '--tray-static' : '--tray')
      assert.deepEqual([command, args, options.windowsHide], ['helper.exe', expectedArgs, true])
      const child = new EventEmitter()
      child.stdin = new PassThrough()
      child.stdout = new PassThrough()
      child.unref = () => {}
      child.killed = false
      child.kill = () => { child.killed = true }
      child.commands = []
      child.stdin.on('data', (line) => child.commands.push(line.toString()))
      processes.push(child)
      return child
    }, ...overrides })
  return { bridge, processes, reports, advance: (ms) => { time += ms } }
}

test('taskbar-only launches lazily, coalesces flashes, and closes stdin on disposal', () => {
  const { bridge, processes, advance, reports } = bridgeHarness()
  assert.equal(processes.length, 0)
  bridge.request(1)
  const [child] = processes
  bridge.request(4)
  child.stdout.write('rea')
  assert.deepEqual(child.commands, [])
  child.stdout.write('dy off\r\n')
  bridge.request(4)
  child.stdout.write('result flashed off\r\n')
  bridge.request(4)
  assert.deepEqual(child.commands, ['attention 0 1\n'])
  advance(700)
  bridge.request(4)
  child.stdout.write('result foreground off\n')
  assert.deepEqual(child.commands, ['attention 0 1\n', 'attention 0 1\n'])
  assert.deepEqual(reports, [])
  bridge.dispose()
  assert.equal(child.stdin.writableEnded, true)
  child.emit('close')
  advance(1000)
  bridge.request(4)
  assert.equal(processes.length, 1)
})

test('both routes merge live categories and an in-flight burst updates tray without a second flash', () => {
  const { bridge, processes: [child], advance, reports } = bridgeHarness({ trayBadge: true })
  let pending = true
  bridge.request(1, () => pending)
  bridge.request(2)
  pending = false
  child.stdout.write('ready idle\n')
  assert.deepEqual(child.commands, ['attention 2 1\n'])
  bridge.request(1)
  bridge.request(4)
  // Even a slow reply must not turn the earlier queued requests into a new flash.
  advance(1000)
  child.stdout.write('result flashed tray-error\n')
  assert.deepEqual(child.commands, ['attention 2 1\n', 'attention 5 0\n'])
  child.stdout.write('result off shown\n')
  bridge.request(4)
  child.stdout.write('result no-target shown\n')
  assert.deepEqual(child.commands, ['attention 2 1\n', 'attention 5 0\n', 'attention 4 1\n'])
  assert.deepEqual(reports, ['tray-error', 'taskbar-no-target'])
  bridge.dispose()
  assert.equal(child.stdin.writableEnded, true)
  child.emit('close')
})

test('tray-only launches eagerly, rechecks eligibility on dispatch, and rejects unexpected statuses', () => {
  const { bridge, processes: [child], reports } = bridgeHarness({ trayBadge: true, taskbarFlash: false })
  let pending = true
  bridge.request(1, () => pending)
  pending = false
  child.stdout.write('ready no-target\n')
  assert.deepEqual(child.commands, [])
  bridge.request(6)
  assert.deepEqual(child.commands, ['attention 6 0\n'])
  child.stdout.write('result flashed shown\n')
  assert.deepEqual(reports, ['tray-no-target', 'helper-protocol'])
  assert.equal(child.stdin.writableEnded, true)
  child.emit('close')
  bridge.dispose()
})

test('static tray mode still delivers badges and independent taskbar flashes', () => {
  const { bridge, processes: [child], reports } = bridgeHarness({ trayBadge: true, trayBlink: false })
  child.stdout.write('ready idle\n')
  bridge.request(1)
  child.stdout.write('result flashed shown\n')
  bridge.request(4)
  child.stdout.write('result off shown\n')
  assert.deepEqual(child.commands, ['attention 1 1\n', 'attention 4 0\n'])
  assert.deepEqual(reports, [])
  bridge.dispose()
  child.emit('close')
})

test('no helper is started if both routes are off, even with tray blink enabled', () => {
  const { bridge, processes } = bridgeHarness({ taskbarFlash: false })
  bridge.request(7)
  assert.equal(processes.length, 0)
  bridge.dispose()
})

test('launch failure is contained with cooldown; hung helpers stop with a deadline', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] })
  let attempts = 0
  const failing = bridgeHarness({ launch() { attempts++; throw new Error('spawn did not work') } })
  failing.bridge.request(1)
  failing.bridge.request(4)
  assert.equal(attempts, 1)
  assert.deepEqual(failing.reports, ['helper-start'])
  failing.advance(5000)
  failing.bridge.request(4)
  assert.equal(attempts, 2)
  failing.bridge.dispose()

  const { bridge, processes, reports } = bridgeHarness()
  bridge.request(1)
  t.mock.timers.tick(5000)
  assert.deepEqual(reports, ['helper-timeout'])
  assert.equal(processes[0].stdin.writableEnded, true)
  t.mock.timers.tick(2000)
  assert.equal(processes[0].killed, true)
  processes[0].emit('close')
  bridge.dispose()
})
