const form = document.querySelector('form');
const token = document.querySelector('#token');
const channel = document.querySelector('#channel');
const instance = document.querySelector('#instance');
const result = document.querySelector('#result');
const fieldset = document.querySelector('fieldset');
const newInstance = document.querySelector('#new-instance');

function resetInstance() {
  instance.value = crypto.randomUUID();
  result.textContent = 'No events sent yet.';
}

resetInstance();
newInstance.addEventListener('click', resetInstance);
channel.addEventListener('change', resetInstance);

form.addEventListener('submit', async event => {
  event.preventDefault();
  const command = event.submitter?.value;
  if (!command) return;
  fieldset.disabled = newInstance.disabled = channel.disabled = true;
  result.textContent = 'Waiting for Stateflows. If execution is paused, continue it in the dashboard.';
  try {
    const registration = channel.value === 'retail' ? 'RetailReview' : 'WholesaleReview';
    const operation = command === 'initialize' ? 'initialize' : 'approve';
    const body = operation === 'initialize' ? {} : { event: { total: command === 'manual-review' ? 1250 : 125 } };
    const response = await fetch(`/stateflows-dashboard/stateMachines/${registration}/${encodeURIComponent(instance.value)}/${operation}`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token.value}`, 'Content-Type': 'application/json' },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(15000)
    });
    if (!response.ok) throw new Error(response.status === 401 ? 'Check the local access token.' : `HTTP ${response.status}.`);
    const { statusText } = await response.json();
    result.textContent = `${event.submitter.textContent}: ${statusText}`;
  } catch (error) {
    result.textContent = `Event result unavailable: ${error.message}`;
  } finally {
    fieldset.disabled = newInstance.disabled = channel.disabled = false;
  }
});
