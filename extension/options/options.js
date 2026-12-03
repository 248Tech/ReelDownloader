const $ = (id) => document.getElementById(id);

let toastTimer = 0;
function showSaved() {
  const t = $('saved');
  t.classList.add('show');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => t.classList.remove('show'), 1400);
}

function debounce(fn, ms) {
  let id = 0;
  return (...args) => { clearTimeout(id); id = setTimeout(() => fn(...args), ms); };
}

function folderValue() {
  return $('folderInput').value.trim().replace(/^[/\\]+|[/\\]+$/g, '') || RD.DEFAULTS.downloadFolder;
}

function updateFolderUI() {
  $('folderField').hidden = !$('quickDownloadCheck').checked;
  $('folderPreview').textContent = `Downloads/${folderValue()}/reel_123….mp4`;
}

async function save(patch) {
  await chrome.storage.sync.set(patch);
  showSaved();
}

document.addEventListener('DOMContentLoaded', async () => {
  $('version').textContent = `ReelDownloader v${chrome.runtime.getManifest().version}`;

  const [s, apiKey] = await Promise.all([
    chrome.storage.sync.get(RD.DEFAULTS),
    RD.getApiKey().catch(() => ''),
  ]);

  $('apiKeyInput').value = apiKey;
  $('quickDownloadCheck').checked = !!s.quickDownload;
  $('folderInput').value = s.downloadFolder;
  $('captionCheck').checked = !!s.captionEnabled;
  $('aiNamingCheck').checked = !!s.aiNaming;
  $('debugCheck').checked = !!s.debugLog;
  updateFolderUI();

  // Toggles save immediately.
  const toggles = {
    quickDownloadCheck: 'quickDownload',
    captionCheck: 'captionEnabled',
    aiNamingCheck: 'aiNaming',
    debugCheck: 'debugLog',
  };
  for (const [id, key] of Object.entries(toggles)) {
    $(id).addEventListener('change', (e) => {
      if (id === 'quickDownloadCheck') updateFolderUI();
      save({ [key]: e.target.checked });
    });
  }

  // Text fields save after typing pauses.
  const saveFolder = debounce(() => save({ downloadFolder: folderValue() }), 500);
  $('folderInput').addEventListener('input', () => { updateFolderUI(); saveFolder(); });

  const saveKey = debounce(async () => {
    await RD.setApiKey($('apiKeyInput').value);
    showSaved();
  }, 500);
  $('apiKeyInput').addEventListener('input', saveKey);
  $('apiKeyInput').addEventListener('change', saveKey); // also on blur / Enter

  $('revealBtn').addEventListener('click', () => {
    const show = $('apiKeyInput').type === 'password';
    $('apiKeyInput').type = show ? 'text' : 'password';
    $('revealBtn').textContent = show ? 'Hide' : 'Show';
    $('revealBtn').setAttribute('aria-pressed', String(show));
  });

  $('openDebugBtn').addEventListener('click', () => {
    chrome.tabs.create({ url: chrome.runtime.getURL('debug/debug.html') });
  });
});
