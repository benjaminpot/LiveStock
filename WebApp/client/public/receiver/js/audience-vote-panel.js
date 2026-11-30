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
        send({ type: 'audience-vote', voteRoundId: this.roundId, voteCameraNumber: Number(button.value) + 1 });
    });
  }

  setState(state, spectator = false) {
    const vote = state?.audienceVotingEnabled ? state.audienceVote : null;
    const selected = state?.selectedIndices?.[0] ?? state?.selectedIndex;
    this.notice.hidden = !state?.cameraDisrupted || state.monitors[selected]?.status === 'overheated';
    this.root.hidden = !vote;
    const roundId = vote?.secondsLeft > 0 ? vote.roundId : 0;
    if (roundId !== this.roundId || spectator !== this.spectator) {
      this.roundId = roundId;
      this.spectator = spectator;
      this.options.replaceChildren();
      if (roundId && spectator) {
        for (const index of vote.options) {
          const monitor = state.monitors[index];
          if (!monitor) continue;
          const button = document.createElement('button');
          button.type = 'button';
          button.value = index;
          button.textContent = monitor.name;
          this.options.append(button);
        }
      }
    }
    if (!vote) return;
    for (const button of this.options.children) {
      button.disabled = vote.votedIndex >= 0;
      button.setAttribute('aria-pressed', String(Number(button.value) === vote.votedIndex));
    }
    const status = roundId ? !spectator ? '觀眾正在票選干擾鏡頭。'
      : vote.votedIndex >= 0 ? '已投票，請等待結果。' : '選一台 CCTV。每輪只能投一次。'
      : vote.secondsToNext > 0 ? '下輪投票準備中。' : '等待獵人和觀眾加入。';
    if (this.status.textContent !== status) this.status.textContent = status;
    const seconds = roundId ? vote.secondsLeft : vote.secondsToNext;
    const timer = seconds > 0 ? `${seconds} 秒` : '';
    if (this.timer.textContent !== timer) this.timer.textContent = timer;
  }
}
