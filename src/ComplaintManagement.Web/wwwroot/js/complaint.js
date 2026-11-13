// Complaint details page: fill the reply box from an approved AI draft.
(function () {
  'use strict';
  const picker = document.getElementById('ai-reply-picker');
  const body = document.getElementById('reply-body');
  const hidden = document.getElementById('reply-suggestion-id');
  if (!picker || !body || !hidden) return;
  picker.addEventListener('change', () => {
    const option = picker.selectedOptions[0];
    body.value = option?.dataset.text ?? '';
    hidden.value = picker.value;        // links the sent message to the AI suggestion (feeds the feedback loop)
  });
  // If the agent rewrites the draft completely the link stays: the reviewer-approved draft was still the starting point.
})();
