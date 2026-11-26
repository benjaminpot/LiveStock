const MESSAGE_LIMIT = 50;
const validName = value => typeof value === 'string' && value.length <= 24 && value.trim() !== '';

export class ChatPanel {
  constructor(root, send) {
    this.list = root.querySelector('[role="log"]');
    this.status = root.querySelector('[data-chat-status]');
    this.input = root.querySelector('input');
    this.button = root.querySelector('button');
    root.querySelector('form').addEventListener('submit', event => {
      event.preventDefault();
      const text = this.input.value.trim();
      if (!this.playerNumber || !text) return;
      if (send({ type: 'chat-send', text })) this.input.value = '';
      else this.status.textContent = '未送出，請確認連線。';
    });
    this.reset();
  }

  receive(message) {
    if (message.type === 'chat-state') {
      if (!Number.isSafeInteger(message.playerNumber) || message.playerNumber <= 0 ||
          !validName(message.displayName)) return;
      this.playerNumber = message.playerNumber;
      this.input.disabled = this.button.disabled = false;
      this.readyText = `已連線 · ${message.displayName}`;
      this.status.textContent = this.readyText;
      return;
    }
    if (!this.playerNumber) return;
    if (message.type === 'chat-result') {
      if (message.status === 'slow-down') this.status.textContent = '傳得太快，請稍候再送。';
      if (message.status === 'invalid') this.status.textContent = '請輸入 160 字以內的單行訊息。';
      return;
    }
    const system = message.type === 'chat-system';
    if (!system && (message.type !== 'chat-message' ||
        !Number.isSafeInteger(message.playerNumber) || message.playerNumber <= 0 || !validName(message.displayName))) return;
    if (typeof message.text !== 'string' || !message.text.trim() || message.text.length > this.input.maxLength) return;
    const own = !system && message.playerNumber === this.playerNumber;
    const row = document.createElement('div');
    const author = document.createElement('strong');
    row.className = system ? 'chat-message chat-system' : 'chat-message';
    author.textContent = system ? '【系統】' : own ? '你：' : `${message.displayName}：`;
    row.append(author, message.text);
    this.list.append(row);
    if (this.list.childElementCount > MESSAGE_LIMIT) this.list.firstElementChild.remove();
    this.list.scrollTop = this.list.scrollHeight;
    if (own) this.status.textContent = this.readyText;
  }

  reset() {
    this.playerNumber = 0;
    this.input.disabled = this.button.disabled = true;
    this.input.value = '';
    this.status.textContent = '連上監視器後即可聊天。';
    this.list.replaceChildren();
  }
}
