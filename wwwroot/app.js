const state = {
  dashboard: null,
  selectedCode: new URLSearchParams(location.hash.slice(1)).get('fund') || localStorage.getItem('selectedFund') || '',
  loading: false
};

const elements = Object.fromEntries([
  'data-state', 'updated-at', 'connection-banner', 'refresh-button', 'add-watch-button', 'add-position-button',
  'total-market-value', 'position-count', 'day-profit-loss', 'total-profit-loss', 'total-profit-loss-rate',
  'watch-count', 'chart-title', 'chart-quote', 'chart-container', 'chart-range', 'alerts', 'quote-table',
  'position-table', 'source-list', 'disclaimer', 'watch-dialog', 'position-dialog', 'watch-form', 'position-form', 'toast',
  'dashboard-fund-search-input', 'dashboard-fund-search-count', 'dashboard-fund-search-feedback', 'dashboard-fund-search-results',
  'watch-fund-search', 'watch-fund-results', 'watch-fund-selected',
  'position-fund-search', 'position-fund-results', 'position-fund-selected'
].map(id => [id, document.getElementById(id)]));

const dashboardFundPickers = {
  watch: { selected: null, timer: null, requestId: 0 },
  position: { selected: null, timer: null, requestId: 0 }
};

const dashboardPageSearch = { query: '', results: [], timer: null, requestId: 0 };

const money = new Intl.NumberFormat('zh-CN', { style: 'currency', currency: 'CNY', minimumFractionDigits: 2 });
const number = new Intl.NumberFormat('zh-CN', { maximumFractionDigits: 2 });
const compact = new Intl.NumberFormat('zh-CN', { notation: 'compact', maximumFractionDigits: 2 });
const beijingTime = new Intl.DateTimeFormat('zh-CN', { timeZone: 'Asia/Shanghai', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false });

function escapeHtml(value) {
  return String(value ?? '').replace(/[&<>'"]/g, character => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', "'": '&#39;', '"': '&quot;' })[character]);
}

function signedClass(value) { return value > 0 ? 'gain' : value < 0 ? 'loss' : ''; }
function signed(value, suffix = '') { return `${value > 0 ? '+' : ''}${number.format(value)}${suffix}`; }
function statusLabel(status) { return ({ live: '实时', closed: '已收盘', stale: '缓存', unavailable: '不可用' })[status] || status; }
function dataStateLabel(value) { return ({ live: '官方实时', closed: '市场已收盘', stale: '显示缓存', partial: '部分数据异常' })[value] || '正在连接'; }

async function api(path, options) {
  let response;
  try {
    response = await fetch(path, { headers: { 'Content-Type': 'application/json' }, ...options });
  } catch {
    throw new Error('本地看板服务已断开，请关闭旧页面并从桌面快捷方式重新打开程序');
  }
  if (!response.ok) {
    const payload = await response.json().catch(() => ({}));
    throw new Error(payload.error || `请求失败（${response.status}）`);
  }
  return response.status === 204 ? null : response.json().catch(() => null);
}

async function loadDashboard(silent = false) {
  if (state.loading) return;
  state.loading = true;
  if (!silent) elements['refresh-button'].disabled = true;
  try {
    state.dashboard = await api('/api/dashboard');
    if (!state.selectedCode || !state.dashboard.quotes.some(item => item.code === state.selectedCode)) {
      state.selectedCode = state.dashboard.quotes[0]?.code || '';
    }
    render();
  } catch (error) {
    showConnectionError(error.message);
  } finally {
    state.loading = false;
    elements['refresh-button'].disabled = false;
  }
}

function render() {
  const dashboard = state.dashboard;
  if (!dashboard) return;
  const summary = dashboard.summary;

  elements['total-market-value'].textContent = money.format(summary.totalMarketValue);
  elements['position-count'].textContent = summary.positionCount ? `${summary.positionCount} 项持仓` : '尚未记录持仓';
  setSignedValue(elements['day-profit-loss'], summary.dayProfitLoss, money.format(summary.dayProfitLoss));
  setSignedValue(elements['total-profit-loss'], summary.totalProfitLoss, money.format(summary.totalProfitLoss));
  elements['total-profit-loss-rate'].textContent = signed(summary.totalProfitLossPercent, '%');
  elements['total-profit-loss-rate'].className = signedClass(summary.totalProfitLossPercent);
  elements['watch-count'].textContent = summary.watchCount;
  elements['updated-at'].textContent = `看板更新 ${beijingTime.format(new Date(dashboard.generatedAt))}`;
  elements['data-state'].textContent = dataStateLabel(dashboard.dataState);
  elements['data-state'].className = `state-badge state-${dashboard.dataState}`;
  elements.disclaimer.textContent = dashboard.disclaimer;

  renderConnectionState(dashboard);
  renderQuotes(dashboard.quotes);
  renderPositions(dashboard.positions);
  renderAlerts(dashboard.alerts);
  renderSources(dashboard.quotes);
  renderChart();
}

function setSignedValue(element, value, text) {
  element.textContent = `${value > 0 ? '+' : ''}${text}`;
  element.className = signedClass(value);
}

function renderConnectionState(dashboard) {
  const problematic = dashboard.quotes.filter(item => item.status === 'stale' || item.status === 'unavailable');
  if (!problematic.length) {
    elements['connection-banner'].hidden = true;
    return;
  }
  elements['connection-banner'].hidden = false;
  elements['connection-banner'].textContent = `有 ${problematic.length} 项官方行情暂不可用。页面保留最后成功值，并已标记为缓存或不可用。`;
}

function showConnectionError(message) {
  elements['connection-banner'].hidden = false;
  elements['connection-banner'].textContent = `本地行情服务连接失败：${message}。已停止自动覆盖页面数据。`;
  elements['data-state'].textContent = '本地服务离线';
  elements['data-state'].className = 'state-badge state-stale';
}

function renderQuotes(quotes) {
  if (!quotes.length) {
    elements['quote-table'].innerHTML = '<div class="empty-state portfolio-empty">还没有自选基金，输入名称即可添加。</div>';
    return;
  }

  elements['quote-table'].innerHTML = quotes.map(quote => {
    const usable = quote.last > 0;
    return `<article class="watch-card">
      <button class="fund-card-open" type="button" data-open-quote="${escapeHtml(quote.code)}">
        <span class="fund-card-heading"><span><strong>${escapeHtml(quote.name)}</strong><small>${escapeHtml(dashboardMarketLabel(quote.market))} · ${escapeHtml(quote.code)}</small></span><span class="fund-card-arrow" aria-hidden="true">›</span></span>
        <span class="watch-card-value"><span><small>${quote.market === 'FUND' ? '最新净值' : '最新价格'}</small><strong>${usable ? number.format(quote.last) : '—'}</strong></span><span class="${signedClass(quote.changePercent)}"><small>日涨跌</small><strong>${usable ? signed(quote.changePercent, '%') : '—'}</strong></span></span>
      </button>
      <div class="fund-card-footer"><span class="status-chip status-${escapeHtml(quote.status)}">${statusLabel(quote.status)}</span><span class="fund-card-actions"><button type="button" data-record-position="${escapeHtml(quote.code)}">记录持仓</button><button type="button" data-remove-watch="${escapeHtml(quote.code)}" aria-label="移除 ${escapeHtml(quote.name)}">移除</button></span></div>
    </article>`;
  }).join('');

  elements['quote-table'].querySelectorAll('[data-open-quote]').forEach(button => button.addEventListener('click', event => {
    const quote = quotes.find(item => item.code === event.currentTarget.dataset.openQuote);
    if (quote) openDashboardFundDetails(quote.market, quote.code);
  }));
  elements['quote-table'].querySelectorAll('[data-record-position]').forEach(button => button.addEventListener('click', event => {
    const quote = quotes.find(item => item.code === event.currentTarget.dataset.recordPosition);
    if (quote) openDashboardFundDialog('position', quote);
  }));
  elements['quote-table'].querySelectorAll('[data-remove-watch]').forEach(button => button.addEventListener('click', removeWatch));
}

function renderPositions(positions) {
  if (!positions.length) {
    elements['position-table'].innerHTML = '<div class="empty-state portfolio-empty"><strong>还没有持有基金</strong><span>点击“记录持仓”，按名称选择基金并录入份额与成本。</span></div>';
    return;
  }
  elements['position-table'].innerHTML = positions.map(position => `<article class="holding-card">
    <button class="fund-card-open" type="button" data-open-position="${escapeHtml(position.code)}" ${position.market ? '' : 'disabled'}>
      <span class="fund-card-heading"><span><strong>${escapeHtml(position.name)}</strong><small>${escapeHtml(dashboardMarketLabel(position.market))} · ${escapeHtml(position.code)}</small></span><span class="fund-card-arrow" aria-hidden="true">›</span></span>
      <span class="holding-metrics">
        <span><small>持有金额</small><strong>${money.format(position.marketValue)}</strong></span>
        <span class="${signedClass(position.profitLoss)}"><small>持有收益</small><strong>${position.profitLoss > 0 ? '+' : ''}${money.format(position.profitLoss)}</strong><em>${signed(position.profitLossPercent, '%')}</em></span>
        <span class="${signedClass(position.dayProfitLoss)}"><small>今日收益</small><strong>${position.dayProfitLoss > 0 ? '+' : ''}${money.format(position.dayProfitLoss)}</strong></span>
        <span><small>最新净值 / 价格</small><strong>${position.last ? number.format(position.last) : '—'}</strong></span>
      </span>
    </button>
    <div class="fund-card-footer"><span>份额 ${number.format(position.units)} · 成本 ${number.format(position.averageCost)}</span><span class="fund-card-actions"><button type="button" data-edit-position="${escapeHtml(position.code)}">更新</button><button type="button" data-remove-position="${escapeHtml(position.code)}" aria-label="删除 ${escapeHtml(position.name)} 持仓">删除</button></span></div>
  </article>`).join('');
  elements['position-table'].querySelectorAll('[data-open-position]').forEach(button => button.addEventListener('click', event => {
    const position = positions.find(item => item.code === event.currentTarget.dataset.openPosition);
    if (position?.market) openDashboardFundDetails(position.market, position.code);
  }));
  elements['position-table'].querySelectorAll('[data-edit-position]').forEach(button => button.addEventListener('click', event => {
    const position = positions.find(item => item.code === event.currentTarget.dataset.editPosition);
    if (!position) return;
    const quote = state.dashboard?.quotes?.find(item => item.code === position.code);
    openDashboardFundDialog('position', quote || { code: position.code, market: '', name: position.name });
    elements['position-form'].elements.units.value = position.units;
    elements['position-form'].elements.averageCost.value = position.averageCost;
  }));
  elements['position-table'].querySelectorAll('[data-remove-position]').forEach(button => button.addEventListener('click', removePosition));
}

function openDashboardFundDetails(market, code) {
  if (typeof openFundDetail !== 'function' || !market) {
    toast('这只基金暂时缺少可用的详情信息');
    return;
  }
  selectFund(code);
  openFundDetail(market, code, 'day', true);
}

function renderAlerts(alerts) {
  elements.alerts.innerHTML = alerts.map(alert => `<article class="alert-item alert-${escapeHtml(alert.level)}">
    <strong>${escapeHtml(alert.title)}</strong><p>${escapeHtml(alert.detail)}</p>
  </article>`).join('');
}

function renderSources(quotes) {
  const sources = [...new Map(quotes.map(quote => [quote.sourceName, quote])).values()];
  elements['source-list'].innerHTML = sources.map(source => `<article class="source-item">
    <strong><span class="source-badge">官方直连</span> ${escapeHtml(source.sourceName)}</strong>
    <span>行情时间：${source.marketTime && source.marketTime !== '0001-01-01T00:00:00+00:00' ? beijingTime.format(new Date(source.marketTime)) : '尚未取得'}</span>
    ${source.sourceUrl ? `<a href="${escapeHtml(source.sourceUrl)}" target="_blank" rel="noreferrer">查看本次数据接口</a>` : '<span>接口暂不可用</span>'}
  </article>`).join('') || '<div class="empty-state">尚无数据来源</div>';
}

function selectFund(code) {
  state.selectedCode = code;
  localStorage.setItem('selectedFund', code);
  history.replaceState(null, '', `#view=dashboard&fund=${encodeURIComponent(code)}`);
  renderQuotes(state.dashboard.quotes);
  renderChart();
}

function renderChart() {
  const quote = state.dashboard.quotes.find(item => item.code === state.selectedCode);
  if (!quote) {
    elements['chart-title'].textContent = '选择观察基金';
    elements['chart-container'].innerHTML = '<div class="empty-state">等待观察标的</div>';
    return;
  }
  elements['chart-title'].textContent = `${quote.name} · ${quote.code}`;
  elements['chart-quote'].innerHTML = quote.last > 0
    ? `<strong class="${signedClass(quote.changePercent)}">${number.format(quote.last)}</strong><span class="${signedClass(quote.changePercent)}">${signed(quote.changePercent, '%')}</span>`
    : '<strong>—</strong><span>暂无行情</span>';
  const points = state.dashboard.history[quote.code] || [];
  if (points.length < 2) {
    elements['chart-container'].innerHTML = `<div class="empty-state">已采集 ${points.length} 个真实数据点；至少需要 2 个点才能绘制走势。</div>`;
    elements['chart-range'].textContent = '本次运行采样';
    return;
  }

  const width = Math.max(320, Math.round(elements['chart-container'].clientWidth || 800));
  const height = 260, padding = { left: 54, right: 76, top: 28, bottom: 34 };
  const values = points.map(point => Number(point.value));
  let min = Math.min(...values), max = Math.max(...values);
  const spread = max - min || Math.max(max * .006, .01);
  min -= spread * .18;
  max += spread * .18;
  const x = index => padding.left + index / (points.length - 1) * (width - padding.left - padding.right);
  const y = value => padding.top + (max - value) / (max - min) * (height - padding.top - padding.bottom);
  const path = points.map((point, index) => `${index ? 'L' : 'M'} ${x(index).toFixed(1)} ${y(Number(point.value)).toFixed(1)}`).join(' ');
  const last = points.at(-1);
  const positive = Number(last.value) >= quote.previousClose;
  const lineColor = positive ? '#c93a3a' : '#16805f';
  const grid = [0, .5, 1].map(ratio => {
    const gridY = padding.top + ratio * (height - padding.top - padding.bottom);
    const label = max - ratio * (max - min);
    return `<line x1="${padding.left}" y1="${gridY}" x2="${width - padding.right}" y2="${gridY}" stroke="#dce3e8" stroke-width="1" />
      <text x="${padding.left - 8}" y="${gridY + 4}" text-anchor="end" fill="#647483" font-size="11">${number.format(label)}</text>`;
  }).join('');
  const area = `${path} L ${x(points.length - 1)} ${height - padding.bottom} L ${x(0)} ${height - padding.bottom} Z`;
  elements['chart-container'].innerHTML = `<svg viewBox="0 0 ${width} ${height}" preserveAspectRatio="none" aria-hidden="true">
    ${grid}
    <path d="${area}" fill="${positive ? '#fff0ef' : '#eaf6f1'}" opacity=".72" />
    <path d="${path}" fill="none" stroke="${lineColor}" stroke-width="3" vector-effect="non-scaling-stroke" />
    <circle cx="${x(points.length - 1)}" cy="${y(Number(last.value))}" r="5" fill="${lineColor}" stroke="#fff" stroke-width="2" />
    <text x="${x(points.length - 1) + 10}" y="${y(Number(last.value)) + 4}" fill="${lineColor}" font-size="12" font-weight="700">${number.format(last.value)}</text>
    <text x="${padding.left}" y="${height - 10}" fill="#647483" font-size="11">${beijingTime.format(new Date(points[0].time))}</text>
    <text x="${width - padding.right}" y="${height - 10}" text-anchor="end" fill="#647483" font-size="11">${beijingTime.format(new Date(last.time))}</text>
  </svg>`;
  elements['chart-range'].textContent = `${points.length} 个真实采样点`;
}

async function manualRefresh() {
  elements['refresh-button'].disabled = true;
  elements['refresh-button'].textContent = '正在刷新…';
  try {
    await api('/api/refresh', { method: 'POST' });
    await loadDashboard(true);
    toast('官方行情已刷新');
  } catch (error) { toast(error.message); }
  finally { elements['refresh-button'].disabled = false; elements['refresh-button'].textContent = '刷新基金数据'; }
}

function dashboardMarketLabel(market) {
  return market === 'SSE' ? '上交所' : market === 'SZSE' ? '深交所' : market === 'FUND' ? '场外基金' : '已记录基金';
}

function dashboardDiscoveryLabel(kind) {
  return kind === 'official' ? '官方目录' : kind === 'public' ? '天天基金' : kind === 'reference' ? '浏览样例' : '名称索引';
}

function setDashboardPageSearchVisibility(visible) {
  elements['dashboard-fund-search-results'].hidden = !visible;
  elements['dashboard-fund-search-input'].setAttribute('aria-expanded', String(visible));
}

async function searchDashboardPageFunds(query) {
  const normalized = query.trim();
  dashboardPageSearch.query = normalized;
  const requestId = ++dashboardPageSearch.requestId;
  if (!normalized) {
    dashboardPageSearch.results = [];
    elements['dashboard-fund-search-count'].textContent = '';
    elements['dashboard-fund-search-feedback'].textContent = '输入几个字符后，相关基金会显示在这里。';
    setDashboardPageSearchVisibility(false);
    return;
  }

  elements['dashboard-fund-search-feedback'].textContent = `正在搜索“${normalized}”…`;
  setDashboardPageSearchVisibility(true);
  elements['dashboard-fund-search-results'].innerHTML = '<div class="empty-state">正在查找基金…</div>';
  try {
    const funds = await api(`/api/funds/search?q=${encodeURIComponent(normalized)}`);
    if (requestId !== dashboardPageSearch.requestId) return;
    dashboardPageSearch.results = funds.slice(0, 12);
    renderDashboardPageSearchResults();
  } catch (error) {
    if (requestId !== dashboardPageSearch.requestId) return;
    dashboardPageSearch.results = [];
    elements['dashboard-fund-search-count'].textContent = '';
    elements['dashboard-fund-search-feedback'].textContent = '搜索暂时不可用';
    elements['dashboard-fund-search-results'].innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
  }
}

function renderDashboardPageSearchResults() {
  const funds = dashboardPageSearch.results;
  elements['dashboard-fund-search-count'].textContent = `${funds.length} 项`;
  elements['dashboard-fund-search-feedback'].textContent = funds.length
    ? `找到 ${funds.length} 只相关基金，点击基金名称查看详情。`
    : '没有找到匹配基金，请尝试完整名称、主题或6位代码。';
  if (!funds.length) {
    elements['dashboard-fund-search-results'].innerHTML = '<div class="empty-state">没有找到匹配基金，请换一个关键词。</div>';
    return;
  }

  elements['dashboard-fund-search-results'].innerHTML = funds.map((fund, index) => {
    const isWatched = state.dashboard?.quotes?.some(quote => quote.code === fund.code && quote.market === fund.market);
    return `<article class="dashboard-search-result-card">
      <button class="dashboard-search-result-main" type="button" data-dashboard-search-open="${index}" aria-label="查看 ${escapeHtml(fund.name)} 详情">
        <span class="fund-result-meta"><span class="source-badge">${escapeHtml(dashboardDiscoveryLabel(fund.discoverySourceKind))}</span><span>${escapeHtml(dashboardMarketLabel(fund.market))} · ${escapeHtml(fund.code)}</span></span>
        <strong>${escapeHtml(fund.name)}</strong>
        <small>${escapeHtml(fund.productType || '公募基金')} · ${escapeHtml(fund.marketDataSource || '公开基金数据')}</small>
      </button>
      <div class="dashboard-search-result-actions">
        <button class="button button-secondary" type="button" data-dashboard-search-watch="${index}" ${isWatched ? 'disabled' : ''}>${isWatched ? '已在自选' : '+ 加入自选'}</button>
        <button class="button button-primary" type="button" data-dashboard-search-position="${index}">记录持仓</button>
      </div>
    </article>`;
  }).join('');

  elements['dashboard-fund-search-results'].querySelectorAll('[data-dashboard-search-open]').forEach(button => button.addEventListener('click', () => {
    const fund = funds[Number(button.dataset.dashboardSearchOpen)];
    if (fund) openDashboardFundDetails(fund.market, fund.code);
  }));
  elements['dashboard-fund-search-results'].querySelectorAll('[data-dashboard-search-watch]').forEach(button => button.addEventListener('click', () => addDashboardPageWatch(funds[Number(button.dataset.dashboardSearchWatch)], button)));
  elements['dashboard-fund-search-results'].querySelectorAll('[data-dashboard-search-position]').forEach(button => button.addEventListener('click', () => {
    const fund = funds[Number(button.dataset.dashboardSearchPosition)];
    if (fund) openDashboardFundDialog('position', fund);
  }));
}

async function addDashboardPageWatch(fund, button) {
  if (!fund || button.disabled) return;
  button.disabled = true;
  button.textContent = '正在添加…';
  try {
    await api('/api/watchlist', { method: 'POST', body: JSON.stringify({ code: fund.code, market: fund.market, displayName: fund.name }) });
    await loadDashboard();
    renderDashboardPageSearchResults();
    toast(`${fund.name} 已加入自选`);
  } catch (error) {
    button.disabled = false;
    button.textContent = '+ 加入自选';
    toast(error.message);
  }
}

function setDashboardFundSelection(kind, fund) {
  const picker = dashboardFundPickers[kind];
  const form = elements[`${kind}-form`];
  picker.selected = fund;
  form.elements.code.value = fund.code;
  form.elements.market.value = fund.market || '';
  form.elements.displayName.value = fund.name || fund.code;
  elements[`${kind}-fund-search`].value = fund.name || fund.code;
  elements[`${kind}-fund-selected`].innerHTML = `<strong>${escapeHtml(fund.name || fund.code)}</strong><span>${escapeHtml(dashboardMarketLabel(fund.market))} · ${escapeHtml(fund.code)}${fund.productType ? ` · ${escapeHtml(fund.productType)}` : ''}</span>`;
  elements[`${kind}-fund-results`].hidden = true;
}

function clearDashboardFundSelection(kind) {
  const picker = dashboardFundPickers[kind];
  const form = elements[`${kind}-form`];
  picker.selected = null;
  form.elements.code.value = '';
  form.elements.market.value = '';
  form.elements.displayName.value = '';
  elements[`${kind}-fund-selected`].innerHTML = `<strong>尚未选择基金</strong><span>${kind === 'position' ? '选择后会自动加入我的看板' : '输入名称或代码后，从搜索结果中选择'}</span>`;
}

function openDashboardFundDialog(kind, preset = null) {
  const form = elements[`${kind}-form`];
  form.reset();
  clearDashboardFundSelection(kind);
  elements[`${kind}-fund-results`].hidden = true;
  if (preset) setDashboardFundSelection(kind, preset);
  elements[`${kind}-dialog`].showModal();
  if (!preset) elements[`${kind}-fund-search`].focus();
}

async function searchDashboardFunds(kind, query) {
  const picker = dashboardFundPickers[kind];
  const requestId = ++picker.requestId;
  const resultsElement = elements[`${kind}-fund-results`];
  const normalized = query.trim();
  clearDashboardFundSelection(kind);
  if (!normalized) {
    resultsElement.hidden = true;
    return;
  }

  resultsElement.hidden = false;
  resultsElement.innerHTML = '<span class="dashboard-fund-result-note">正在搜索基金…</span>';
  try {
    const funds = await api(`/api/funds/search?q=${encodeURIComponent(normalized)}`);
    if (requestId !== picker.requestId) return;
    resultsElement.innerHTML = funds.length ? funds.slice(0, 12).map((fund, index) => `
      <button type="button" data-dashboard-fund-index="${index}">
        <span><strong>${escapeHtml(fund.name)}</strong><small>${escapeHtml(dashboardMarketLabel(fund.market))} · ${escapeHtml(fund.code)} · ${escapeHtml(fund.productType)}</small></span>
        <span>选择</span>
      </button>`).join('') : '<span class="dashboard-fund-result-note">没有找到匹配基金，请尝试完整名称或6位代码。</span>';
    resultsElement.querySelectorAll('[data-dashboard-fund-index]').forEach(button => {
      button.addEventListener('click', () => setDashboardFundSelection(kind, funds[Number(button.dataset.dashboardFundIndex)]));
    });
  } catch (error) {
    if (requestId === picker.requestId) resultsElement.innerHTML = `<span class="dashboard-fund-result-note">${escapeHtml(error.message)}</span>`;
  }
}

async function submitWatch(event) {
  event.preventDefault();
  if (!dashboardFundPickers.watch.selected) { toast('请先从搜索结果中选择基金'); return; }
  const data = Object.fromEntries(new FormData(event.currentTarget));
  try {
    await api('/api/watchlist', { method: 'POST', body: JSON.stringify(data) });
    elements['watch-dialog'].close(); event.currentTarget.reset(); await loadDashboard(); toast('观察基金已添加');
  } catch (error) { toast(error.message); }
}

async function submitPosition(event) {
  event.preventDefault();
  if (!dashboardFundPickers.position.selected) { toast('请先从搜索结果中选择基金'); return; }
  const values = Object.fromEntries(new FormData(event.currentTarget));
  const data = { code: values.code, market: values.market, displayName: values.displayName, units: Number(values.units), averageCost: Number(values.averageCost) };
  try {
    await api('/api/positions', { method: 'POST', body: JSON.stringify(data) });
    elements['position-dialog'].close(); event.currentTarget.reset(); await loadDashboard(); toast('持仓已保存');
  } catch (error) { toast(error.message); }
}

async function removeWatch(event) {
  const code = event.currentTarget.dataset.removeWatch;
  if (!confirm(`从观察列表移除 ${code}？持仓记录不会自动删除。`)) return;
  await api(`/api/watchlist/${code}`, { method: 'DELETE' }); await loadDashboard(); toast('已移除观察基金');
}

async function removePosition(event) {
  const code = event.currentTarget.dataset.removePosition;
  if (!confirm(`删除 ${code} 的本地持仓记录？`)) return;
  await api(`/api/positions/${code}`, { method: 'DELETE' }); await loadDashboard(); toast('持仓记录已删除');
}

let toastTimer;
function toast(message) {
  elements.toast.textContent = message;
  elements.toast.classList.add('is-visible');
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => elements.toast.classList.remove('is-visible'), 2600);
}

elements['refresh-button'].addEventListener('click', manualRefresh);
elements['add-watch-button'].addEventListener('click', () => openDashboardFundDialog('watch'));
elements['add-position-button'].addEventListener('click', () => openDashboardFundDialog('position'));
elements['dashboard-fund-search-input'].addEventListener('input', event => {
  clearTimeout(dashboardPageSearch.timer);
  dashboardPageSearch.timer = setTimeout(() => searchDashboardPageFunds(event.target.value), 260);
});
elements['dashboard-fund-search-input'].addEventListener('keydown', event => {
  if (event.key === 'Enter' && dashboardPageSearch.results.length) {
    event.preventDefault();
    const fund = dashboardPageSearch.results[0];
    openDashboardFundDetails(fund.market, fund.code);
  } else if (event.key === 'ArrowDown') {
    event.preventDefault();
    elements['dashboard-fund-search-results'].querySelector('button')?.focus();
  } else if (event.key === 'Escape') {
    event.currentTarget.value = '';
    searchDashboardPageFunds('');
  }
});
document.querySelectorAll('[data-dashboard-topic]').forEach(button => button.addEventListener('click', () => {
  elements['dashboard-fund-search-input'].value = button.dataset.dashboardTopic;
  searchDashboardPageFunds(button.dataset.dashboardTopic);
  elements['dashboard-fund-search-input'].focus();
}));
elements['watch-form'].addEventListener('submit', submitWatch);
elements['position-form'].addEventListener('submit', submitPosition);
['watch', 'position'].forEach(kind => elements[`${kind}-fund-search`].addEventListener('input', event => {
  clearTimeout(dashboardFundPickers[kind].timer);
  dashboardFundPickers[kind].timer = setTimeout(() => searchDashboardFunds(kind, event.target.value), 280);
}));
document.querySelectorAll('[data-close-dialog]').forEach(button => button.addEventListener('click', () => button.closest('dialog').close()));
window.addEventListener('online', () => { toast('网络已恢复，正在刷新'); manualRefresh(); });
window.addEventListener('offline', () => showConnectionError('电脑当前离线'));
window.addEventListener('dashboard-service-state', event => {
  if (!event.detail?.online) {
    showConnectionError('后台服务已断开，请关闭旧页面并从桌面快捷方式重新打开程序');
    if (dashboardPageSearch.query) {
      elements['dashboard-fund-search-feedback'].textContent = '后台服务已断开，恢复连接后会自动重新搜索。';
      elements['dashboard-fund-search-results'].innerHTML = '<div class="empty-state">当前页面已失去后台连接，请重新打开桌面快捷方式。</div>';
      setDashboardPageSearchVisibility(true);
    }
    return;
  }

  if (state.dashboard) loadDashboard(true);
  if (dashboardPageSearch.query) searchDashboardPageFunds(dashboardPageSearch.query);
});
let resizeTimer;
window.addEventListener('resize', () => {
  clearTimeout(resizeTimer);
  resizeTimer = setTimeout(renderChart, 120);
});

loadDashboard();
setInterval(() => { if (document.visibilityState === 'visible') loadDashboard(true); }, 30000);
