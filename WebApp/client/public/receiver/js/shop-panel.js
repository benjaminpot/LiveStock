import { MAX_INT, ITEM_IDS, isShopInt, readShopSnapshot } from './shop-snapshot.js';
const RESULT_MESSAGES = {
  success: '購買成功。',
  'insufficient-funds': '餘額不足，未購買。',
  'invalid-item': '商品無效，未購買。',
  'invalid-request': '購買請求無效，請重新購買。',
  'unknown-player': '玩家尚未就緒，請重新連線。',
  'inventory-full': '庫存已滿，未購買。',
  'stale-request': '購買請求已過期，請重新購買。',
  unavailable: '此場景未開放商店。'
};
const format = value => new Intl.NumberFormat().format(value);

export class ShopPanel {
  constructor(root, onPurchase) {
    this.root = root;
    this.onPurchase = onPurchase;
    this.status = root.querySelector('[data-shop-status]');
    this.cards = ITEM_IDS.map(id => {
      const card = root.querySelector(`[data-shop-item="${id}"]`);
      const button = card.querySelector('[data-shop-buy]');
      button.addEventListener('click', () => this.buy(id));
      return { id, button, name: card.querySelector('[data-shop-name]'),
        price: card.querySelector('[data-shop-price]'), quantity: card.querySelector('[data-shop-quantity]') };
    });
    this.reset();
  }

  setMode(state) {
    this.mode = state?.mode ?? 'normal';
    this.renderButtons();
  }

  setMoneyState(state) {
    if (state?.type !== 'money-state' || !isShopInt(state.balance) || state.balance === this.balance) return;
    this.balance = state.balance;
    this.renderButtons();
  }

  setState(state) {
    const items = readShopSnapshot(state, this.lastRequestId);
    if (!items) return;
    this.lastRequestId = state.lastRequestId;
    this.sequence = Math.max(this.sequence, state.lastRequestId);
    if (!this.items) this.feedback = '商店已就緒；每次購買一件。';
    this.items = items;
    for (const card of this.cards) {
      const item = items.get(card.id);
      card.name.textContent = item.name;
      card.price.textContent = format(item.price);
      card.quantity.textContent = format(item.quantity);
    }
    this.renderButtons();
  }

  buy(itemId) {
    if (this.pending || this.purchaseBlock(itemId)) return;
    const requestId = ++this.sequence;
    this.pending = { requestId, itemId };
    this.feedback = '購買處理中，請稍候…';
    this.resultStatus = '';
    if (this.onPurchase({ type: 'shop-buy', itemId, requestId }) === false) {
      this.pending = null;
      this.feedback = '購買未送出，請確認連線。';
    }
    this.renderButtons();
  }

  showResult(result) {
    if (result?.type !== 'shop-result' || !isShopInt(result.requestId) || result.requestId === 0 ||
        typeof result.status !== 'string' || !Object.hasOwn(RESULT_MESSAGES, result.status) || !this.pending ||
        result.requestId !== this.pending.requestId || result.itemId !== this.pending.itemId) return;
    this.pending = null;
    this.feedback = RESULT_MESSAGES[result.status];
    this.resultStatus = result.status;
    this.renderButtons();
  }

  purchaseBlock(itemId) {
    if (this.mode === 'ended') return '本局已結束';
    if (this.mode === 'crazy') return '暫停購買';
    const item = this.items?.get(itemId);
    if (!item) return '尚未開放';
    if (this.sequence >= MAX_INT) return '請重新連線';
    if (this.balance === null) return '等待餘額';
    return this.balance < item.price ? '餘額不足' : '';
  }

  renderButtons() {
    for (const card of this.cards) {
      const blocked = this.purchaseBlock(card.id);
      card.button.disabled = !!blocked || !!this.pending;
      const label = this.pending?.itemId === card.id && this.mode === 'normal'
        ? '購買中…' : blocked || '購買 1 件';
      if (card.button.textContent !== label) card.button.textContent = label;
    }
    const feedback = this.mode === 'crazy' ? '瘋狂模式中，暫停購買；原有道具已保留。'
      : this.mode === 'ended' ? '本局已結束，無法購買。'
        : this.items && !this.pending && this.sequence >= MAX_INT ? '請重新連線後繼續購買。' : this.feedback;
    if (this.status.textContent !== feedback) this.status.textContent = feedback;
    this.status.dataset.result = this.mode === 'normal' ? this.resultStatus : '';
  }

  reset() {
    this.mode = 'normal';
    this.items = null;
    this.balance = null;
    this.pending = null;
    this.lastRequestId = 0;
    this.sequence = 0;
    for (const card of this.cards) {
      card.name.textContent = '—';
      card.price.textContent = '—';
      card.quantity.textContent = '—';
    }
    this.feedback = '商店尚未開放，等待伺服器商品資料。';
    this.resultStatus = '';
    this.renderButtons();
  }
}
