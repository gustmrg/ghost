'use strict'

// Matches ConversationRegistry.GracePeriod: past this, the server has already dropped us.
const GRACE_MS = 10 * 60 * 1000
const MAX_STORED_MESSAGES = 1000
// sessionStorage holds about 5 MB; leave room so a few files don't make saving fail.
const MAX_STORED_CHARS = 3_000_000
// Matches ConversationRegistry.MaxMessageLength; longer text is sent as message.txt.
const MAX_TEXT = 2000
const COUNTER_FROM = 1800
const FILE_NAME = 'message.txt'
const FILE_PREVIEW_LINES = 8
const FILE_PREVIEW_CHARS = 800
const NOTE_MS = 5000
const VIEWS = ['home', 'invite', 'waiting', 'chat', 'notice']

const ERRORS = {
  conversation_not_found: 'This chat does not exist or has already ended.',
  conversation_full: 'This chat already has two people in it.',
  session_expired: 'This chat has ended.',
  already_in_conversation: 'This tab is already in a chat.',
  not_in_conversation: 'You are no longer in this chat.',
  server_full: 'Ghost is at capacity right now. Try again in a few minutes.',
  rate_limited: 'Slow down a little and try again.',
  invalid_message: 'Messages must have between 1 and 2000 characters, and files up to 100,000.',
  peer_absent: 'There is nobody else in this chat.',
  peer_backlog_full: 'They have been away for a while. Wait for them to come back.',
}

const el = (id) => document.getElementById(id)

// The conversation lives only in this tab: memory plus sessionStorage, so a reload keeps it
// and closing the tab throws it away.
let session = null
let connection = null
let connected = false
let closingOnPurpose = false
let retryTimer = null
let noteTimer = null
// Highest peer message we have already acknowledged, so receipts are sent only when they move.
let acked = { delivered: 0, read: 0 }
// Ids of file messages shown in full; renderMessages rebuilds the list, so this lives outside the DOM.
const expandedFiles = new Set()

function show(view) {
  for (const name of VIEWS) el(name).hidden = name !== view
}

function errorText(code) {
  return ERRORS[code] ?? 'Something went wrong. Please try again.'
}

function storageKey(conversationId) {
  return `ghost:${conversationId}`
}

function save() {
  if (!session) return
  session.messages = session.messages.slice(-MAX_STORED_MESSAGES)
  try {
    sessionStorage.setItem(storageKey(session.conversationId), JSON.stringify(storedSession()))
  } catch {
    // Storage can be unavailable; the chat still works, it just won't survive a reload.
  }
}

// Large files can outgrow the storage quota; drop the oldest messages from the saved copy only.
function storedSession() {
  let total = 0
  let keepFrom = session.messages.length
  while (keepFrom > 0 && total + (session.messages[keepFrom - 1].text?.length ?? 0) <= MAX_STORED_CHARS) {
    keepFrom--
    total += session.messages[keepFrom].text?.length ?? 0
  }
  return keepFrom === 0 ? session : { ...session, messages: session.messages.slice(keepFrom) }
}

function restore(conversationId) {
  try {
    return JSON.parse(sessionStorage.getItem(storageKey(conversationId)))
  } catch {
    return null
  }
}

function forget() {
  if (session) {
    try {
      sessionStorage.removeItem(storageKey(session.conversationId))
    } catch {}
  }
  session = null
  history.replaceState(null, '', location.pathname)
}

function getConnection() {
  if (connection) return connection

  connection = new signalR.HubConnectionBuilder()
    .withUrl('/hub')
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount, elapsedMilliseconds }) =>
        elapsedMilliseconds < GRACE_MS ? Math.min(1000 * 2 ** previousRetryCount, 15000) : null,
    })
    .configureLogging(signalR.LogLevel.Warning)
    .build()

  connection.on('PeerJoined', onPeerJoined)
  connection.on('PeerAway', () => updatePeer({ peerOnline: false }))
  connection.on('PeerBack', () => updatePeer({ peerOnline: true }))
  connection.on('PeerLeft', onPeerLeft)
  connection.on('Message', onMessage)
  connection.on('Replaced', onReplaced)
  connection.on('Receipt', onReceipt)

  connection.onreconnecting(() => setConnected(false, 'Reconnecting…'))
  connection.onreconnected(() => void resume())
  connection.onclose(() => {
    if (closingOnPurpose || !session) return
    setConnected(false, 'Disconnected. Trying again…')
    retryTimer = setTimeout(connectAndResume, 5000)
  })

  return connection
}

async function ensureStarted() {
  const conn = getConnection()
  if (conn.state === signalR.HubConnectionState.Disconnected) await conn.start()
  if (conn.state !== signalR.HubConnectionState.Connected) throw new Error('Not connected')
}

async function connectAndResume() {
  clearTimeout(retryTimer)
  const conn = getConnection()
  if (!session || conn.state !== signalR.HubConnectionState.Disconnected) return

  setConnected(false, 'Connecting…')
  try {
    await conn.start()
  } catch {
    setConnected(false, "Can't reach Ghost. Trying again…")
    retryTimer = setTimeout(connectAndResume, 5000)
    return
  }
  await resume()
}

async function resume() {
  if (!session) return

  let result
  try {
    result = await connection.invoke('Resume', session.conversationId, session.secret)
  } catch {
    return // The connection dropped again; onclose or the automatic reconnect takes it from here.
  }

  if (result.error) {
    endWithNotice('Chat ended', errorText(result.error))
    return
  }

  const latest = result.value
  if (session.peer && !latest.peer && !session.peerGone) {
    session.peerGone = true
    addSystem(`${session.peer.nickname} left the chat.`)
  }
  if (latest.peer) {
    session.peer = latest.peer
    session.met = true
  }
  session.peerOnline = latest.peerOnline
  session.messages.push(...latest.pending)
  mergeReceipt(latest.peerReceipt)

  save()
  route()
  setConnected(true)
  // The server keeps watermarks monotonic, so resending after a reconnect is harmless.
  acked = { delivered: 0, read: 0 }
  acknowledge()
}

function enter(started) {
  session = {
    conversationId: started.conversationId,
    secret: started.secret,
    me: started.me,
    peer: started.peer,
    peerOnline: started.peerOnline,
    met: Boolean(started.peer),
    peerGone: false,
    peerReceipt: started.peerReceipt,
    messages: [],
  }
  acked = { delivered: 0, read: 0 }

  history.replaceState(null, '', `#${session.conversationId}`)
  save()
  route()
  setConnected(true)
}

function route() {
  if (!session) return show('home')

  if (!session.met) {
    el('link').value = `${location.origin}/#${session.conversationId}`
    show('waiting')
    return
  }

  show('chat')
  renderChat()
}

function setConnected(value, message = null) {
  connected = value
  const banner = el('banner')
  banner.textContent = message ?? ''
  banner.hidden = !message
  if (session?.met) renderChat()
}

function endWithNotice(title, text) {
  forget()
  el('notice-title').textContent = title
  el('notice-text').textContent = text
  show('notice')
}

function onPeerJoined(peer) {
  if (!session) return
  Object.assign(session, { peer, peerOnline: true, peerGone: false, met: true })
  save()
  route()
}

function onPeerLeft() {
  if (!session || session.peerGone) return
  Object.assign(session, { peerOnline: false, peerGone: true })
  addSystem(`${session.peer?.nickname ?? 'They'} left the chat. It ends when you leave too.`)
  save()
  route()
}

function updatePeer(changes) {
  if (!session) return
  Object.assign(session, changes)
  save()
  if (session.met) renderChat()
}

function onMessage(message) {
  if (!session) return
  session.messages.push(message)
  save()
  renderMessages()
  acknowledge()
}

function onReceipt(receipt) {
  if (!session) return
  mergeReceipt(receipt)
  save()
  renderMessages()
}

// Never let a receipt go backwards, e.g. after the peer left and the server forgot their watermarks.
function mergeReceipt(receipt) {
  const current = session.peerReceipt ?? { deliveredUpTo: 0, readUpTo: 0 }
  session.peerReceipt = {
    deliveredUpTo: Math.max(current.deliveredUpTo, receipt.deliveredUpTo),
    readUpTo: Math.max(current.readUpTo, receipt.readUpTo),
  }
}

function latestPeerSeq() {
  let latest = 0
  for (const message of session.messages) {
    if (message.seq && message.senderId !== session.me.id) latest = Math.max(latest, message.seq)
  }
  return latest
}

function acknowledge() {
  if (!session?.met || session.peerGone || !connected) return

  const latest = latestPeerSeq()
  const read = !document.hidden && document.hasFocus()
  if (latest <= (read ? acked.read : acked.delivered)) return

  acked.delivered = latest
  if (read) acked.read = latest
  connection.send('Ack', latest, read).catch(() => {})
}

function onReplaced() {
  closingOnPurpose = true
  void connection.stop().finally(() => {
    closingOnPurpose = false
  })
  endWithNotice('Opened in another tab', 'This chat moved to another tab, so it was closed here.')
}

function addSystem(text) {
  session.messages.push({ system: true, text })
}

function renderChat() {
  const { peer, peerOnline, peerGone, me } = session

  el('peer-name').textContent = peer?.nickname ?? 'Someone'
  el('me-name').textContent = me.nickname

  const status = el('peer-status')
  status.textContent = peerGone ? 'Left the chat' : peerOnline ? 'Online' : 'Away, may come back'
  status.classList.toggle('online', !peerGone && peerOnline)

  const canSend = connected && !peerGone
  el('input').disabled = !canSend
  el('send').disabled = !canSend
  el('input').placeholder = peerGone ? 'They left. Nobody will receive new messages.' : 'Message'

  renderMessages()
}

function renderMessages(scrollToEnd = false) {
  const list = el('messages')
  const nearBottom = list.scrollHeight - list.scrollTop - list.clientHeight < 80
  const items = session.messages.map(renderMessage)
  if (!session.peerGone && session.messages.every((message) => message.system)) {
    items.unshift(renderMessage({ system: true, text: `You are talking to ${session.peer?.nickname ?? 'someone'}. Say hi!` }))
  }
  list.replaceChildren(...items)
  if (scrollToEnd || nearBottom) list.scrollTop = list.scrollHeight
}

function renderMessage(message) {
  const item = document.createElement('li')

  if (message.system) {
    item.className = 'system'
    item.textContent = message.text
    return item
  }

  item.className = ['message', message.senderId === session.me.id && 'mine', message.isFile && 'file', message.status]
    .filter(Boolean)
    .join(' ')
  item.append(message.isFile ? renderFile(message) : message.text)

  if (message.status === 'failed') {
    const note = document.createElement('span')
    note.className = 'note'
    note.textContent = message.error
    item.append(note)
  } else {
    const meta = document.createElement('span')
    meta.className = 'meta'
    const time = document.createElement('time')
    time.dateTime = message.sentAt
    time.textContent = message.status === 'sending'
      ? 'Sending…'
      : new Date(message.sentAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
    meta.append(time)
    if (message.senderId === session.me.id && message.seq) meta.append(renderReceipt(message.seq))
    item.append(meta)
  }

  return item
}

function renderFile(message) {
  const card = document.createElement('div')

  const header = document.createElement('div')
  header.className = 'file-header'
  const name = document.createElement('strong')
  name.textContent = FILE_NAME
  const size = document.createElement('span')
  size.textContent = formatSize(new Blob([message.text]).size)
  header.append(name, size)

  const lines = message.text.split('\n')
  const preview = lines.slice(0, FILE_PREVIEW_LINES).join('\n').slice(0, FILE_PREVIEW_CHARS)
  const expanded = expandedFiles.has(message.id)
  const content = document.createElement('pre')
  content.textContent = expanded ? message.text : preview

  const actions = document.createElement('div')
  actions.className = 'file-actions'
  if (preview.length < message.text.length) {
    const toggle = document.createElement('button')
    toggle.type = 'button'
    toggle.textContent = expanded ? 'Collapse' : `Expand (${lines.length} lines)`
    toggle.addEventListener('click', () => {
      if (expanded) expandedFiles.delete(message.id)
      else expandedFiles.add(message.id)
      renderMessages()
    })
    actions.append(toggle)
  }
  const download = document.createElement('button')
  download.type = 'button'
  download.textContent = 'Download'
  download.addEventListener('click', () => downloadText(message.text))
  actions.append(download)

  card.append(header, content, actions)
  return card
}

function downloadText(text) {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/plain;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = FILE_NAME
  link.click()
  URL.revokeObjectURL(url)
}

function formatSize(bytes) {
  return bytes < 1024 ? `${bytes} B` : `${(bytes / 1024).toFixed(1)} KB`
}

function renderReceipt(seq) {
  const { deliveredUpTo, readUpTo } = session.peerReceipt ?? { deliveredUpTo: 0, readUpTo: 0 }
  const [state, marks, label] = seq <= readUpTo
    ? ['read', '✓✓', 'Read']
    : seq <= deliveredUpTo
      ? ['delivered', '✓✓', 'Delivered']
      : ['sent', '✓', 'Sent']

  const receipt = document.createElement('span')
  receipt.className = `receipt ${state}`
  receipt.textContent = marks
  receipt.title = label
  receipt.setAttribute('aria-label', label)
  return receipt
}

async function createChat() {
  const button = el('start')
  button.disabled = true
  el('home-error').hidden = true

  try {
    await ensureStarted()
    const result = await connection.invoke('Create')
    if (result.error) showError('home-error', errorText(result.error))
    else enter(result.value)
  } catch {
    showError('home-error', "Couldn't reach Ghost. Please try again.")
  } finally {
    button.disabled = false
  }
}

async function joinChat() {
  const button = el('join')
  button.disabled = true
  el('invite-error').hidden = true

  try {
    await ensureStarted()
    const result = await connection.invoke('Join', location.hash.slice(1))
    if (result.error) endWithNotice("Can't join", errorText(result.error))
    else enter(result.value)
  } catch {
    showError('invite-error', "Couldn't reach Ghost. Please try again.")
  } finally {
    button.disabled = false
  }
}

async function leaveChat() {
  if (session?.met && !confirm('Leave this chat? It will be gone from this tab.')) return

  clearTimeout(retryTimer)
  if (connected) {
    try {
      await connection.invoke('Leave')
    } catch {}
  }
  forget()
  show('home')
}

async function sendMessage(text) {
  const isFile = text.length > MAX_TEXT
  const message = {
    id: `local-${Date.now()}-${Math.random()}`,
    senderId: session.me.id,
    text,
    isFile,
    sentAt: new Date().toISOString(),
    status: 'sending',
  }
  session.messages.push(message)
  save()
  renderMessages(true)

  try {
    const result = await connection.invoke(isFile ? 'SendFile' : 'Send', text)
    if (result.error) Object.assign(message, { status: 'failed', error: errorText(result.error) })
    else Object.assign(message, result.value, { status: undefined })
  } catch {
    Object.assign(message, { status: 'failed', error: 'Not sent. Check your connection.' })
  }

  if (session) {
    save()
    renderMessages()
  }
}

function showError(id, text) {
  el(id).textContent = text
  el(id).hidden = false
}

async function copyLink() {
  const input = el('link')
  input.select()
  try {
    await navigator.clipboard.writeText(input.value)
    el('copy').textContent = 'Copied'
    setTimeout(() => (el('copy').textContent = 'Copy'), 2000)
  } catch {
    // Clipboard API needs a secure context; the text is selected for a manual copy.
  }
}

function updateCounter() {
  const input = el('input')
  const counter = el('counter')
  const length = input.value.length
  const asFile = length > MAX_TEXT
  counter.hidden = length < COUNTER_FROM
  counter.textContent = asFile
    ? `Will be sent as ${FILE_NAME} · ${length.toLocaleString()} / ${input.maxLength.toLocaleString()}`
    : `${length} / ${MAX_TEXT}`
  counter.classList.toggle('full', length >= input.maxLength)
  el('send').textContent = asFile ? 'Send file' : 'Send'
  updateComposerMeta()
}

function showComposerNote(text) {
  clearTimeout(noteTimer)
  el('composer-note').textContent = text
  el('composer-note').hidden = false
  updateComposerMeta()
  noteTimer = setTimeout(hideComposerNote, NOTE_MS)
}

function hideComposerNote() {
  clearTimeout(noteTimer)
  el('composer-note').hidden = true
  updateComposerMeta()
}

function updateComposerMeta() {
  el('composer-meta').hidden = el('counter').hidden && el('composer-note').hidden
}

// maxlength cuts pasted text silently; tell the user so they don't send half a message by accident.
function warnIfPasteTruncated(event) {
  const input = el('input')
  const pasted = (event.clipboardData?.getData('text') ?? '').replace(/\r\n?/g, '\n')
  const selected = input.selectionEnd - input.selectionStart
  const room = input.maxLength - input.value.length + selected
  if (pasted.length > room) showComposerNote(`Pasted text was cut to fit the ${input.maxLength.toLocaleString()}-character limit.`)
}

function resizeInput() {
  const input = el('input')
  input.style.height = 'auto'
  // scrollHeight excludes the border, but box-sizing is border-box, so add it back.
  input.style.height = `${input.scrollHeight + input.offsetHeight - input.clientHeight}px`
  input.style.overflowY = input.scrollHeight > input.clientHeight ? 'auto' : 'hidden'
}

function init() {
  el('start').addEventListener('click', createChat)
  el('join').addEventListener('click', joinChat)
  el('copy').addEventListener('click', copyLink)
  el('cancel').addEventListener('click', leaveChat)
  el('leave').addEventListener('click', leaveChat)
  el('restart').addEventListener('click', () => show('home'))

  el('composer').addEventListener('submit', (event) => {
    event.preventDefault()
    const input = el('input')
    const text = input.value
    if (!text.trim() || !session) return
    input.value = ''
    resizeInput()
    updateCounter()
    hideComposerNote()
    void sendMessage(text)
  })

  el('input').addEventListener('input', () => {
    resizeInput()
    updateCounter()
  })
  el('input').addEventListener('paste', warnIfPasteTruncated)
  el('input').addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
      event.preventDefault()
      el('composer').requestSubmit()
    }
  })

  // Mobile browsers drop sockets of background tabs; reconnect as soon as the tab is back.
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && session) void connectAndResume()
    acknowledge()
  })
  window.addEventListener('focus', acknowledge)

  // Pasting a different invite link into this tab.
  window.addEventListener('hashchange', () => location.reload())

  const conversationId = location.hash.slice(1)
  if (!conversationId) return show('home')

  const saved = restore(conversationId)
  if (!saved) return show('invite')

  session = saved
  route()
  void connectAndResume()
}

init()
