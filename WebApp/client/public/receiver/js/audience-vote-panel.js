const yesNoChoices = [[1, '要'], [2, '不要']];
// Servers before the event catalog sent only the id.
const legacyLabels = { 'camera-obstruction': '遮擋所有監視器畫面', 'extra-apple': '追加一顆蘋果' };

export class AudienceVotePanel {
  constructor(root, notice, send) {
    this.root = root;
    this.notice = notice;
    this.status = root.querySelector('[data-vote-status]');
    this.timer = root.querySelector('[data-vote-timer]');
    this.options = root.querySelector('[data-vote-options]');
    this.options.addEventListener('click', event => {
      const button = event.target.closest('button');
      if (button && !button.disabled)
        send({ type: 'audience-vote', voteRoundId: this.roundId, voteChoice: Number(button.value) });
    });
  }

  setState(state, spectator = false) {
    const vote = state?.audienceVotingEnabled ? state.audienceVote : null;
    const selected = state?.selectedIndices?.[0] ?? state?.selectedIndex;
    this.notice.hidden = !state?.allCamerasDisrupted || state.monitors[selected]?.status === 'overheated';
    this.root.hidden = !vote;
    const roundId = vote?.secondsLeft > 0 ? vote.roundId : 0;
    // Pick-one votes send one label per event; the ballot is the 1-based option number.
    const labels = Array.isArray(vote?.optionLabels) ? vote.optionLabels : [];
    const multi = Boolean(roundId) && labels.length >= 2;
    this.root.toggleAttribute('data-voting-open', Boolean(roundId));
    if (roundId !== this.roundId || spectator !== this.spectator) {
      this.roundId = roundId;
      this.spectator = spectator;
      this.options.replaceChildren();
      if (roundId && spectator) {
        const choices = multi ? labels.map((label, i) => [i + 1, label]) : yesNoChoices;
        for (const [value, label] of choices) {
          const button = document.createElement('button');
          button.type = 'button';
          button.value = value;
          button.textContent = label;
          this.options.append(button);
        }
      }
    }
    if (!vote) return;
    for (const button of this.options.children) {
      button.disabled = vote.votedChoice > 0;
      button.setAttribute('aria-pressed', String(Number(button.value) === vote.votedChoice));
    }
    // The server sends each event's display name (editable in server_config.yml).
    const label = vote.kindLabel || legacyLabels[vote.kind];
    const question = label ? `「${label}」` : '這個事件';
    const status = roundId && multi ? !spectator ? '觀眾正在投票選擇隨機事件。'
      : vote.votedChoice > 0 ? '已投票，請等待結果。' : '選出要發生的隨機事件！每輪只能投一次。'
      : roundId ? !spectator ? `觀眾正在投票是否發生${question}。`
      : vote.votedChoice > 0 ? '已投票，請等待結果。' : `要不要發生${question}？每輪只能投一次。`
      : vote.secondsToNext > 0 ? '下輪投票準備中。' : '等待觀眾加入。';
    if (this.status.textContent !== status) this.status.textContent = status;
    const seconds = roundId ? vote.secondsLeft : vote.secondsToNext;
    const timer = seconds > 0 ? `${seconds} 秒` : '';
    if (this.timer.textContent !== timer) this.timer.textContent = timer;
  }
}
