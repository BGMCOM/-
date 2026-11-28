const researchState = {
  initialized: false,
  selected: { market: 'SSE', code: '510300', name: '沪深300ETF' },
  tool: 'screen',
  candidates: [],
  report: null,
  providers: [],
  assistantProvider: localStorage.getItem('assistantProvider') || 'local',
  assistantModel: localStorage.getItem('assistantModel') || 'local-evidence',
  apiKeyProvider: 'openai',
  searchTimer: null,
  searchRequestId: 0
};

const researchElements = Object.fromEntries([
  'research-view', 'research-selected-market', 'research-selected-name', 'research-selected-code',
  'research-selected-status', 'research-fund-input', 'research-fund-results', 'research-candidates',
  'research-run-screen', 'research-screen-status', 'research-screen-results', 'research-screen-note',
  'research-backtest-form', 'backtest-invested', 'backtest-value', 'backtest-return', 'backtest-drawdown',
  'backtest-chart', 'backtest-note', 'research-refresh-report', 'research-report-summary',
  'research-report-sections', 'research-report-note', 'assistant-messages', 'assistant-form',
  'assistant-provider', 'assistant-model', 'assistant-mode', 'assistant-provider-note',
  'assistant-key-settings-button', 'api-key-dialog', 'api-key-form', 'api-key-provider-list',
  'api-key-status', 'api-key-input', 'api-key-delete-button', 'api-key-save-button'
].map(id => [id, document.getElementById(id)]));

function initializeResearch() {
  if (researchState.initialized) return;
  researchState.initialized = true;
  const route = new URLSearchParams(location.hash.slice(1));
  const saved = readSavedResearchFund();
  const market = route.get('market') || saved?.market;
  const code = route.get('code') || saved?.code;
  const name = saved && saved.code === code ? saved.name : code;
  if (market && /^[0-9]{6}$/.test(code || '') && ['SSE', 'SZSE', 'FUND'].includes(market.toUpperCase())) {
    researchState.selected = { market: market.toUpperCase(), code, name: name || code };
  }
  renderResearchSelection();
  switchResearchTool(route.get('tool') || 'screen', false);
  loadAssistantProviders();
  loadResearchCandidates();
  loadResearchReport();
}

function researchRouteSuffix() {
  const fund = researchState.selected;
  return `&market=${encodeURIComponent(fund.market)}&code=${encodeURIComponent(fund.code)}&tool=${encodeURIComponent(researchState.tool)}`;
}

function openResearchForFund(market, code, name) {
  selectResearchFund({ market, code, name });
  showAppView('research', false);
  history.pushState(null, '', `#view=research${researchRouteSuffix()}`);
  window.scrollTo({ top: 0, behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
}

function readSavedResearchFund() {
  try { return JSON.parse(localStorage.getItem('researchFund') || 'null'); }
  catch { return null; }
}

function selectResearchFund(fund) {
  researchState.selected = {
    market: fund.market.toUpperCase(),
    code: fund.code,
    name: fund.name || fund.code
  };
  researchState.report = null;
  localStorage.setItem('researchFund', JSON.stringify(researchState.selected));
  renderResearchSelection();
  resetResearchOutputsForSelection();
  ensureSelectedCandidate();
  renderResearchCandidates();
  researchElements['research-fund-input'].value = '';
  researchElements['research-fund-results'].hidden = true;
  if (!researchElements['research-view'].hidden) history.replaceState(null, '', `#view=research${researchRouteSuffix()}`);
  loadResearchReport();
}

function resetResearchOutputsForSelection() {
  const name = escapeHtml(researchState.selected.name || researchState.selected.code);
  researchElements['research-screen-status'].textContent = `已切换到 ${researchState.selected.name || researchState.selected.code}，请重新运行候选筛查。`;
  researchElements['research-screen-results'].innerHTML = '<tr><td colspan="6"><div class="empty-state">候选基金已变更，请重新筛选</div></td></tr>';
  ['backtest-invested', 'backtest-value', 'backtest-return', 'backtest-drawdown'].forEach(id => {
    researchElements[id].textContent = '—';
    researchElements[id].className = '';
  });
  researchElements['backtest-chart'].innerHTML = '<div class="empty-state">基金已变更，请重新运行回测</div>';
  researchElements['backtest-note'].textContent = '按交易日收盘价模拟，未计费率、分红和复权影响。';
  researchElements['assistant-messages'].innerHTML = `<article class="assistant-message assistant-message-system">已切换到 ${name}。我只引用这只基金的交易所行情和本地计算结果。</article>`;
}

function renderResearchSelection() {
  const fund = researchState.selected;
  researchElements['research-selected-market'].textContent = fundMarketLabel(fund.market);
  researchElements['research-selected-name'].textContent = fund.name;
  researchElements['research-selected-code'].textContent = `${fund.market} · ${fund.code}`;
  researchElements['research-selected-status'].textContent = researchState.report
    ? researchState.report.dataStatus === 'stale' ? '使用最后缓存' : '分析已更新'
    : '等待分析';
}

async function loadResearchCandidates() {
  try {
    const funds = await api('/api/funds/search?q=');
    researchState.candidates = funds.slice(0, 8).map(item => ({ ...item, selected: true }));
    ensureSelectedCandidate();
    renderResearchCandidates();
  } catch (error) {
    researchElements['research-screen-status'].textContent = `候选目录读取失败：${error.message}`;
  }
}

function ensureSelectedCandidate() {
  const current = researchState.selected;
  const existing = researchState.candidates.find(item => item.code === current.code && item.market === current.market);
  if (existing) {
    existing.selected = true;
    existing.name = current.name || existing.name;
    return;
  }
  researchState.candidates.unshift({ ...current, selected: true, productType: '场内基金' });
  researchState.candidates = researchState.candidates.slice(0, 12);
}

function renderResearchCandidates() {
  researchElements['research-candidates'].innerHTML = researchState.candidates.map((item, index) => `
    <button type="button" class="research-candidate ${item.selected ? 'is-selected' : ''}" data-candidate-index="${index}" aria-pressed="${item.selected}">
      <span>${escapeHtml(item.name || item.code)}</span><small>${escapeHtml(item.code)}</small>
    </button>`).join('');
  researchElements['research-candidates'].querySelectorAll('[data-candidate-index]').forEach(button => {
    button.addEventListener('click', () => {
      const candidate = researchState.candidates[Number(button.dataset.candidateIndex)];
      const selectedCount = researchState.candidates.filter(item => item.selected).length;
      if (candidate.selected && selectedCount <= 2) {
        toast('至少保留 2 只候选基金');
        return;
      }
      candidate.selected = !candidate.selected;
      renderResearchCandidates();
    });
  });
}

async function searchResearchFunds(query) {
  const requestId = ++researchState.searchRequestId;
  if (!query.trim()) {
    researchElements['research-fund-results'].hidden = true;
    return;
  }
  researchElements['research-fund-results'].hidden = false;
  researchElements['research-fund-results'].innerHTML = '<div class="empty-state">正在搜索基金…</div>';
  try {
    const funds = await api(`/api/funds/search?q=${encodeURIComponent(query.trim())}`);
    if (requestId !== researchState.searchRequestId) return;
    researchElements['research-fund-results'].innerHTML = funds.length ? funds.slice(0, 10).map((item, index) => `
      <button type="button" data-research-result="${index}">
        <span><strong>${escapeHtml(item.name)}</strong><small>${escapeHtml(item.market)} · ${escapeHtml(item.code)}</small></span>
        <span>选择</span>
      </button>`).join('') : '<div class="empty-state">没有找到可验证的场内基金</div>';
    researchElements['research-fund-results'].querySelectorAll('[data-research-result]').forEach(button => {
      button.addEventListener('click', () => selectResearchFund(funds[Number(button.dataset.researchResult)]));
    });
  } catch (error) {
    if (requestId === researchState.searchRequestId) researchElements['research-fund-results'].innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
  }
}

async function runResearchScreen() {
  const candidates = researchState.candidates.filter(item => item.selected).map(item => ({
    code: item.code,
    market: item.market,
    name: item.name
  }));
  const button = researchElements['research-run-screen'];
  button.disabled = true;
  button.textContent = '正在筛选…';
  researchElements['research-screen-status'].textContent = `正在读取 ${candidates.length} 只基金的官方历史行情，首次可能需要几十秒…`;
  try {
    const response = await api('/api/research/screen', { method: 'POST', body: JSON.stringify({ candidates }) });
    renderResearchScreen(response);
  } catch (error) {
    researchElements['research-screen-status'].textContent = error.message;
  } finally {
    button.disabled = false;
    button.textContent = '开始筛选';
  }
}

function renderResearchScreen(response) {
  researchElements['research-screen-status'].textContent = `${response.rankScope} · 更新 ${beijingTime.format(new Date(response.retrievedAt))}`;
  researchElements['research-screen-note'].textContent = response.disclaimer;
  researchElements['research-screen-results'].innerHTML = response.items.map(item => {
    const metrics = item.metrics;
    const resultClass = item.result === '符合' ? 'screen-pass' : item.result === '未符合' ? 'screen-fail' : 'screen-incomplete';
    return `<tr>
      <td><span class="fund-name">${escapeHtml(item.name)}</span><span class="fund-code">${escapeHtml(item.market)} · ${escapeHtml(item.code)}</span></td>
      <td>${formatResearchPercent(metrics?.return3Month)}</td>
      <td>${formatResearchPercent(metrics?.return6Month)}</td>
      <td>${formatResearchPercent(metrics?.return1Year)}</td>
      <td class="loss">${metrics ? formatResearchPercent(metrics.maximumDrawdown) : '—'}</td>
      <td><details class="screen-result ${resultClass}"><summary>${escapeHtml(item.result)}</summary>${item.conditions.length ? `<ul>${item.conditions.map(value => `<li>${escapeHtml(value)}</li>`).join('')}</ul>` : `<p>${escapeHtml(item.error || '暂无数据')}</p>`}</details></td>
    </tr>`;
  }).join('');
}

async function runBacktest(event) {
  event.preventDefault();
  const requestedFund = `${researchState.selected.market}-${researchState.selected.code}`;
  const submit = event.currentTarget.querySelector('button[type="submit"]');
  const values = Object.fromEntries(new FormData(event.currentTarget));
  submit.disabled = true;
  submit.textContent = '正在计算…';
  researchElements['backtest-chart'].innerHTML = '<div class="empty-state">正在读取官方历史行情并运行策略…</div>';
  try {
    const result = await api('/api/research/backtest', {
      method: 'POST',
      body: JSON.stringify({
        code: researchState.selected.code,
        market: researchState.selected.market,
        amount: Number(values.amount),
        years: Number(values.years),
        frequency: values.frequency,
        strategy: values.strategy
      })
    });
    if (requestedFund !== `${researchState.selected.market}-${researchState.selected.code}`) return;
    renderBacktest(result);
  } catch (error) {
    researchElements['backtest-chart'].innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
  } finally {
    submit.disabled = false;
    submit.textContent = '运行回测';
  }
}

function renderBacktest(result) {
  researchElements['backtest-invested'].textContent = money.format(result.totalInvested);
  researchElements['backtest-value'].textContent = money.format(result.finalValue);
  setResearchSigned(researchElements['backtest-return'], result.returnOnCost, signed(result.returnOnCost, '%'));
  researchElements['backtest-drawdown'].textContent = formatResearchPercent(result.underlyingMaximumDrawdown);
  researchElements['backtest-drawdown'].className = 'loss';
  researchElements['backtest-note'].textContent = `${strategyLabel(result.strategy)} · ${result.transactionCount} 次投入 · ${result.dataSource} · ${result.disclaimer}`;
  renderBacktestChart(result.series);
}

function renderBacktestChart(series) {
  if (!series?.length) {
    researchElements['backtest-chart'].innerHTML = '<div class="empty-state">没有可绘制的回测数据</div>';
    return;
  }
  const width = 920, height = 300, padding = { left: 70, right: 25, top: 28, bottom: 38 };
  const maximum = Math.max(...series.map(item => Math.max(Number(item.invested), Number(item.marketValue))), 1);
  const x = index => padding.left + index / Math.max(1, series.length - 1) * (width - padding.left - padding.right);
  const y = value => height - padding.bottom - Number(value) / maximum * (height - padding.top - padding.bottom);
  const path = key => series.map((item, index) => `${index ? 'L' : 'M'} ${x(index).toFixed(1)} ${y(item[key]).toFixed(1)}`).join(' ');
  const grid = [0, .5, 1].map(ratio => {
    const gridY = height - padding.bottom - ratio * (height - padding.top - padding.bottom);
    return `<line x1="${padding.left}" y1="${gridY}" x2="${width - padding.right}" y2="${gridY}" stroke="#dce3e8" />
      <text x="${padding.left - 8}" y="${gridY + 4}" text-anchor="end" fill="#647483" font-size="11">${escapeHtml(compact.format(maximum * ratio))}</text>`;
  }).join('');
  researchElements['backtest-chart'].innerHTML = `<svg viewBox="0 0 ${width} ${height}" aria-hidden="true">
    ${grid}
    <path d="${path('invested')}" fill="none" stroke="#8798a1" stroke-width="2" stroke-dasharray="6 5" vector-effect="non-scaling-stroke" />
    <path d="${path('marketValue')}" fill="none" stroke="#245c73" stroke-width="3" vector-effect="non-scaling-stroke" />
    <text x="${padding.left}" y="${height - 10}" fill="#647483" font-size="11">${escapeHtml(series[0].date)}</text>
    <text x="${width - padding.right}" y="${height - 10}" text-anchor="end" fill="#647483" font-size="11">${escapeHtml(series.at(-1).date)}</text>
  </svg><div class="backtest-legend"><span><i class="legend-value"></i>模拟市值</span><span><i class="legend-invested"></i>累计投入</span></div>`;
  researchElements['backtest-chart'].setAttribute('aria-label', `回测从${series[0].date}到${series.at(-1).date}，期末累计投入${series.at(-1).invested}元，模拟市值${series.at(-1).marketValue}元`);
}

async function loadResearchReport() {
  const fund = researchState.selected;
  researchElements['research-selected-status'].textContent = '正在读取官方行情';
  researchElements['research-report-sections'].innerHTML = '<div class="empty-state">正在计算收益、波动和回撤…</div>';
  try {
    const report = await api(`/api/research/${fund.market}/${fund.code}`);
    if (fund.code !== researchState.selected.code || fund.market !== researchState.selected.market) return;
    researchState.report = report;
    researchState.selected.name = report.quote.name || researchState.selected.name;
    localStorage.setItem('researchFund', JSON.stringify(researchState.selected));
    renderResearchSelection();
    renderResearchReport(report);
  } catch (error) {
    researchElements['research-selected-status'].textContent = '分析暂不可用';
    researchElements['research-report-sections'].innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
  }
}

function renderResearchReport(report) {
  const metrics = report.metrics;
  const values = [
    ['近一年', formatResearchPercent(metrics.return1Year), metrics.return1Year],
    ['年化波动', formatMagnitudePercent(metrics.annualizedVolatility), null],
    ['最大回撤', formatResearchPercent(metrics.maximumDrawdown), metrics.maximumDrawdown],
    ['样本交易日', number.format(metrics.tradingDays), null]
  ];
  researchElements['research-report-summary'].innerHTML = values.map(([label, value, signedValue]) => `<div><span>${label}</span><strong class="${signedValue === null ? '' : signedClass(signedValue)}">${escapeHtml(value)}</strong></div>`).join('');
  researchElements['research-report-sections'].innerHTML = report.sections.map(section => `<article class="report-section report-${escapeHtml(section.level)}"><strong>${escapeHtml(section.title)}</strong><p>${escapeHtml(section.detail)}</p></article>`).join('');
  researchElements['research-report-note'].textContent = `${report.dataSource} · ${beijingTime.format(new Date(report.retrievedAt))} · ${report.disclaimer}`;
}

async function askResearchAssistant(question) {
  const requestedFund = `${researchState.selected.market}-${researchState.selected.code}`;
  appendAssistantMessage('user', question);
  const provider = researchState.providers.find(item => item.id === researchState.assistantProvider);
  const loading = appendAssistantMessage('system', provider?.id === 'local'
    ? '正在核对当前基金的公开行情与本地计算结果…'
    : `正在调用 ${provider?.name || '联网模型'}，并附带当前基金的结构化证据…`);
  try {
    const response = await api('/api/assistant', {
      method: 'POST',
      body: JSON.stringify({
        ...researchState.selected,
        question,
        provider: researchState.assistantProvider,
        model: researchState.assistantModel
      })
    });
    if (requestedFund !== `${researchState.selected.market}-${researchState.selected.code}`) {
      loading.remove();
      return;
    }
    loading.remove();
    appendAssistantResponse(response);
  } catch (error) {
    loading.textContent = error.message;
  }
}

async function loadAssistantProviders() {
  try {
    researchState.providers = await api('/api/assistant/providers');
    const selected = researchState.providers.find(item => item.id === researchState.assistantProvider && item.configured)
      || researchState.providers.find(item => item.id === 'local');
    researchState.assistantProvider = selected?.id || 'local';
    renderAssistantProviders();
  } catch (error) {
    researchState.providers = [{ id: 'local', name: '本地证据模式', configured: true, defaultModel: 'local-evidence', models: ['local-evidence'], setupVariable: '' }];
    researchState.assistantProvider = 'local';
    renderAssistantProviders();
    researchElements['assistant-provider-note'].textContent = `模型列表读取失败：${error.message}`;
  }
}

function renderAssistantProviders() {
  const providerSelect = researchElements['assistant-provider'];
  providerSelect.innerHTML = researchState.providers.map(provider => `
    <option value="${escapeHtml(provider.id)}" ${provider.configured ? '' : 'disabled'}>
      ${escapeHtml(provider.name)}${provider.configured ? '' : `（未配置 ${provider.setupVariable}）`}
    </option>`).join('');
  providerSelect.value = researchState.assistantProvider;
  renderAssistantModels();
}

function renderAssistantModels() {
  const provider = researchState.providers.find(item => item.id === researchState.assistantProvider)
    || researchState.providers[0];
  const models = provider?.models || ['local-evidence'];
  if (!models.includes(researchState.assistantModel)) researchState.assistantModel = provider?.defaultModel || models[0];
  researchElements['assistant-model'].innerHTML = models.map(model => `<option value="${escapeHtml(model)}">${escapeHtml(model)}</option>`).join('');
  researchElements['assistant-model'].value = researchState.assistantModel;
  researchElements['assistant-model'].disabled = provider?.id === 'local';
  researchElements['assistant-mode'].textContent = provider?.id === 'local' ? '本地证据模式' : `${provider?.name} · 联网模式`;
  researchElements['assistant-provider-note'].textContent = provider?.id === 'local'
    ? '不调用联网大模型，只使用可验证行情、净值和本地计算。'
    : provider?.environmentConfigured
      ? `已配置 ${provider?.name}；当前优先使用后端环境变量。`
      : `已配置 ${provider?.name}；密钥已由当前 Windows 用户加密保存在本机。`;
  localStorage.setItem('assistantProvider', researchState.assistantProvider);
  localStorage.setItem('assistantModel', researchState.assistantModel);
}

async function openApiKeyDialog() {
  const button = researchElements['assistant-key-settings-button'];
  button.disabled = true;
  try {
    await loadAssistantProviders();
    const configurable = researchState.providers.filter(provider => provider.id !== 'local');
    const selectedProvider = configurable.find(provider => provider.id === researchState.assistantProvider)
      || configurable.find(provider => provider.id === researchState.apiKeyProvider)
      || configurable[0];
    researchState.apiKeyProvider = selectedProvider?.id || 'openai';
    renderApiKeySettings();
    researchElements['api-key-dialog'].showModal();
  } catch (error) {
    toast(`无法读取模型配置：${error.message}`);
  } finally {
    button.disabled = false;
  }
}

function renderApiKeySettings() {
  const configurable = researchState.providers.filter(provider => provider.id !== 'local');
  const provider = configurable.find(item => item.id === researchState.apiKeyProvider) || configurable[0];
  if (!provider) return;
  researchState.apiKeyProvider = provider.id;
  researchElements['api-key-provider-list'].innerHTML = configurable.map(item => {
    const source = item.environmentConfigured ? '环境变量' : item.savedKeyConfigured ? '已加密' : '未配置';
    return `<button class="api-key-provider-item ${item.id === provider.id ? 'is-active' : ''}" type="button" data-key-provider="${escapeHtml(item.id)}">
      <span><strong>${escapeHtml(item.name)}</strong><small>${escapeHtml(item.setupVariable)}</small></span>
      <span class="api-key-state ${item.configured ? 'is-configured' : ''}">${source}</span>
    </button>`;
  }).join('');
  researchElements['api-key-provider-list'].querySelectorAll('[data-key-provider]').forEach(button => {
    button.addEventListener('click', () => {
      researchState.apiKeyProvider = button.dataset.keyProvider;
      renderApiKeySettings();
      researchElements['api-key-input'].focus();
    });
  });
  researchElements['api-key-input'].value = '';
  researchElements['api-key-delete-button'].disabled = !provider.savedKeyConfigured;
  researchElements['api-key-save-button'].textContent = provider.savedKeyConfigured ? '替换页面密钥' : '保存页面密钥';
  researchElements['api-key-status'].textContent = provider.environmentConfigured
    ? `${provider.name} 已通过 ${provider.setupVariable} 配置，环境变量优先。${provider.savedKeyConfigured ? '另有一个页面密钥作为备用。' : ''}`
    : provider.savedKeyConfigured
      ? `${provider.name} 的页面密钥已加密保存。输入新密钥可直接替换。`
      : `${provider.name} 尚未配置。保存后即可在模型服务中选择。`;
}

async function saveApiKey(event) {
  event.preventDefault();
  const providerId = researchState.apiKeyProvider;
  const apiKey = researchElements['api-key-input'].value.trim();
  if (!apiKey) return;
  const saveButton = researchElements['api-key-save-button'];
  saveButton.disabled = true;
  try {
    await api(`/api/assistant/providers/${encodeURIComponent(providerId)}/key`, {
      method: 'PUT',
      body: JSON.stringify({ apiKey })
    });
    researchElements['api-key-input'].value = '';
    researchState.assistantProvider = providerId;
    await loadAssistantProviders();
    researchState.apiKeyProvider = providerId;
    renderApiKeySettings();
    toast('API Key 已在本机加密保存');
  } catch (error) {
    toast(error.message);
  } finally {
    saveButton.disabled = false;
  }
}

async function deleteApiKey() {
  const provider = researchState.providers.find(item => item.id === researchState.apiKeyProvider);
  if (!provider?.savedKeyConfigured || !confirm(`删除 ${provider.name} 的页面密钥？环境变量不会受到影响。`)) return;
  const deleteButton = researchElements['api-key-delete-button'];
  deleteButton.disabled = true;
  try {
    await api(`/api/assistant/providers/${encodeURIComponent(provider.id)}/key`, { method: 'DELETE' });
    await loadAssistantProviders();
    researchState.apiKeyProvider = provider.id;
    renderApiKeySettings();
    toast('页面密钥已删除');
  } catch (error) {
    toast(error.message);
  } finally {
    deleteButton.disabled = false;
  }
}

function appendAssistantMessage(role, text) {
  const article = document.createElement('article');
  article.className = `assistant-message assistant-message-${role}`;
  article.textContent = text;
  researchElements['assistant-messages'].appendChild(article);
  article.scrollIntoView({ block: 'nearest' });
  return article;
}

function appendAssistantResponse(response) {
  const article = document.createElement('article');
  article.className = 'assistant-message assistant-message-assistant';
  article.innerHTML = `<p>${escapeHtml(response.answer)}</p>
    <details><summary>查看引用证据</summary><ul>${response.evidence.map(item => `<li>${escapeHtml(item)}</li>`).join('')}</ul></details>
    <div class="assistant-next">${response.suggestedActions.map(item => `<span>${escapeHtml(item)}</span>`).join('')}</div>
    <small>${escapeHtml(response.mode)}</small>`;
  researchElements['assistant-messages'].appendChild(article);
  article.scrollIntoView({ block: 'nearest' });
}

function switchResearchTool(tool, updateUrl = true) {
  if (!['screen', 'backtest', 'report'].includes(tool)) tool = 'screen';
  researchState.tool = tool;
  document.querySelectorAll('[data-research-tool]').forEach(button => button.classList.toggle('is-active', button.dataset.researchTool === tool));
  ['screen', 'backtest', 'report'].forEach(name => {
    document.getElementById(`research-${name}-panel`).hidden = name !== tool;
  });
  if (tool === 'report' && !researchState.report && updateUrl) loadResearchReport();
  if (updateUrl && !researchElements['research-view'].hidden) history.replaceState(null, '', `#view=research${researchRouteSuffix()}`);
}

function formatResearchPercent(value) {
  return value === null || value === undefined ? '—' : signed(Number(value), '%');
}

function formatMagnitudePercent(value) {
  return value === null || value === undefined ? '—' : `${number.format(Number(value))}%`;
}

function setResearchSigned(element, value, text) {
  element.textContent = text;
  element.className = signedClass(value);
}

function strategyLabel(value) {
  return ({ fixed: '固定金额', drawdown: '涨跌 5% 动态投入', ma200: '200 日均线加投' })[value] || value;
}

document.querySelectorAll('[data-research-tool]').forEach(button => button.addEventListener('click', () => switchResearchTool(button.dataset.researchTool)));
researchElements['research-fund-input'].addEventListener('input', event => {
  clearTimeout(researchState.searchTimer);
  researchState.searchTimer = setTimeout(() => searchResearchFunds(event.target.value), 280);
});
researchElements['research-run-screen'].addEventListener('click', runResearchScreen);
researchElements['research-backtest-form'].addEventListener('submit', runBacktest);
researchElements['research-refresh-report'].addEventListener('click', loadResearchReport);
researchElements['assistant-key-settings-button'].addEventListener('click', openApiKeyDialog);
researchElements['api-key-form'].addEventListener('submit', saveApiKey);
researchElements['api-key-delete-button'].addEventListener('click', deleteApiKey);
researchElements['assistant-form'].addEventListener('submit', event => {
  event.preventDefault();
  const input = event.currentTarget.elements.question;
  const question = input.value.trim();
  if (!question) return;
  input.value = '';
  askResearchAssistant(question);
});
researchElements['assistant-provider'].addEventListener('change', event => {
  researchState.assistantProvider = event.target.value;
  researchState.assistantModel = researchState.providers.find(item => item.id === event.target.value)?.defaultModel || 'local-evidence';
  renderAssistantModels();
});
researchElements['assistant-model'].addEventListener('change', event => {
  researchState.assistantModel = event.target.value;
  localStorage.setItem('assistantModel', researchState.assistantModel);
});
document.querySelectorAll('[data-assistant-prompt]').forEach(button => button.addEventListener('click', () => askResearchAssistant(button.dataset.assistantPrompt)));
document.addEventListener('click', event => {
  if (!event.target.closest('.research-search-wrap')) researchElements['research-fund-results'].hidden = true;
});

if (new URLSearchParams(location.hash.slice(1)).get('view') === 'research') initializeResearch();
