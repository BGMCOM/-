const exploreState = {
  query: '',
  results: [],
  detail: null,
  detailMarket: '',
  detailCode: '',
  period: 'day',
  selectedCandle: -1,
  searchTimer: null,
  requestId: 0
};

function fundMarketLabel(market) {
  return market === 'SSE' ? '上交所' : market === 'SZSE' ? '深交所' : '场外基金';
}

const exploreElements = Object.fromEntries([
  'explore-view', 'research-view', 'dashboard-view', 'fund-search-home', 'fund-detail-view', 'fund-search-input',
  'fund-search-count', 'fund-result-title', 'fund-search-results', 'detail-back-button', 'detail-market',
  'detail-code', 'detail-name', 'detail-time', 'detail-last', 'detail-change', 'detail-open', 'detail-high',
  'detail-low', 'detail-prev-close', 'detail-amount', 'kline-selected-summary', 'kline-canvas', 'kline-loading',
  'detail-source', 'detail-watch-button', 'detail-research-button', 'detail-position-button'
].map(id => [id, document.getElementById(id)]));

function showAppView(view, updateUrl = true) {
  ['explore', 'research', 'dashboard'].forEach(name => {
    exploreElements[`${name}-view`].hidden = name !== view;
  });
  document.querySelectorAll('[data-app-view]').forEach(button => button.classList.toggle('is-active', button.dataset.appView === view));
  if (view === 'dashboard') {
    loadDashboard(true);
    if (updateUrl) history.pushState(null, '', `#view=dashboard${state.selectedCode ? `&fund=${encodeURIComponent(state.selectedCode)}` : ''}`);
  } else if (view === 'research') {
    if (typeof initializeResearch === 'function') initializeResearch();
    if (updateUrl) history.pushState(null, '', `#view=research${typeof researchRouteSuffix === 'function' ? researchRouteSuffix() : ''}`);
  } else if (updateUrl) {
    history.pushState(null, '', '#view=explore');
  }
}

async function searchFunds(query = '') {
  exploreState.query = query.trim();
  const requestId = ++exploreState.requestId;
  exploreElements['fund-search-results'].innerHTML = '<div class="empty-state">正在查找场内基金…</div>';
  exploreElements['fund-result-title'].textContent = exploreState.query ? `“${exploreState.query}”的搜索结果` : '常见指数样例';
  try {
    const results = await api(`/api/funds/search?q=${encodeURIComponent(exploreState.query)}`);
    if (requestId !== exploreState.requestId) return;
    exploreState.results = results;
    renderFundResults();
  } catch (error) {
    if (requestId !== exploreState.requestId) return;
    exploreElements['fund-search-results'].innerHTML = `<div class="empty-state">${escapeHtml(error.message)}</div>`;
    exploreElements['fund-search-count'].textContent = '';
  }
}

function renderFundResults() {
  const results = exploreState.results;
  exploreElements['fund-search-count'].textContent = `${results.length} 项`;
  if (!results.length) {
    exploreElements['fund-search-results'].innerHTML = '<div class="empty-state">没有找到可用官方行情验证的场内基金。可以换一个名称或指数主题。</div>';
    return;
  }

  exploreElements['fund-search-results'].innerHTML = results.map(item => {
    const discoveryLabel = item.discoverySourceKind === 'official' ? '官方目录' : item.discoverySourceKind === 'reference' ? '浏览样例' : item.discoverySourceKind === 'public' ? '天天基金' : '名称索引';
    return `<article class="fund-result-card" data-fund-code="${escapeHtml(item.code)}" data-fund-market="${escapeHtml(item.market)}">
      <div>
        <div class="fund-result-meta"><span class="source-badge">${escapeHtml(discoveryLabel)}</span><span>${escapeHtml(fundMarketLabel(item.market))} · ${escapeHtml(item.code)}</span><span>${escapeHtml(item.productType)}</span></div>
        <h3>${escapeHtml(item.name)}</h3>
        <p class="fund-result-source">数据源：${escapeHtml(item.marketDataSource)}</p>
      </div>
      <button type="button" class="button button-secondary" aria-label="查看 ${escapeHtml(item.name)} K线">查看K线</button>
    </article>`;
  }).join('');

  exploreElements['fund-search-results'].querySelectorAll('.fund-result-card').forEach(card => {
    const open = () => openFundDetail(card.dataset.fundMarket, card.dataset.fundCode, 'day', true);
    card.addEventListener('click', event => { if (!event.target.closest('a')) open(); });
    card.querySelector('button').addEventListener('click', event => { event.stopPropagation(); open(); });
  });
}

async function openFundDetail(market, code, period = 'day', updateUrl = true) {
  exploreState.detailMarket = market;
  exploreState.detailCode = code;
  exploreState.period = period;
  exploreState.selectedCandle = -1;
  exploreElements['fund-search-home'].hidden = true;
  exploreElements['fund-detail-view'].hidden = false;
  showAppView('explore', false);
  document.querySelectorAll('[data-period]').forEach(button => button.classList.toggle('is-active', button.dataset.period === period));
  setDetailLoading();
  if (updateUrl) history.pushState(null, '', `#view=detail&market=${encodeURIComponent(market)}&code=${encodeURIComponent(code)}&period=${period}`);
  window.scrollTo({ top: 0, behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });

  try {
    const limit = window.innerWidth <= 640 ? 80 : 120;
    exploreState.detail = await api(`/api/funds/${market}/${code}?period=${period}&limit=${limit}`);
    renderFundDetail();
  } catch (error) {
    exploreElements['kline-loading'].hidden = false;
    exploreElements['kline-loading'].textContent = error.message;
    exploreElements['detail-source'].textContent = '官方K线暂不可用，请稍后重试。';
  }
}

function setDetailLoading() {
  exploreElements['detail-market'].textContent = exploreState.detailMarket;
  exploreElements['detail-code'].textContent = exploreState.detailCode;
  exploreElements['detail-name'].textContent = '正在读取基金详情';
  exploreElements['detail-time'].textContent = '等待交易所官方行情';
  ['detail-last', 'detail-change', 'detail-open', 'detail-high', 'detail-low', 'detail-prev-close', 'detail-amount'].forEach(id => {
    exploreElements[id].textContent = '—';
    exploreElements[id].className = '';
  });
  exploreElements['kline-loading'].hidden = false;
  exploreElements['kline-loading'].textContent = '正在读取交易所官方K线…';
}

function renderFundDetail() {
  const detail = exploreState.detail;
  const quote = detail.quote;
  exploreElements['detail-market'].textContent = fundMarketLabel(quote.market);
  exploreElements['detail-code'].textContent = quote.code;
  exploreElements['detail-name'].textContent = quote.name || quote.code;
  exploreElements['detail-time'].textContent = `${quote.market === 'FUND' ? '净值日期' : '行情时间'} ${beijingTime.format(new Date(quote.marketTime))} · ${statusLabel(quote.status)}`;
  exploreElements['detail-last'].textContent = quote.last ? number.format(quote.last) : '—';
  exploreElements['detail-change'].textContent = quote.last ? `${signed(quote.change)} · ${signed(quote.changePercent, '%')}` : '暂无最新价';
  exploreElements['detail-last'].className = signedClass(quote.changePercent);
  exploreElements['detail-change'].className = signedClass(quote.changePercent);
  exploreElements['detail-open'].textContent = quote.market === 'FUND' ? '—' : quote.open ? number.format(quote.open) : '—';
  exploreElements['detail-high'].textContent = quote.market === 'FUND' ? '—' : quote.high ? number.format(quote.high) : '—';
  exploreElements['detail-low'].textContent = quote.market === 'FUND' ? '—' : quote.low ? number.format(quote.low) : '—';
  exploreElements['detail-prev-close'].textContent = quote.previousClose ? number.format(quote.previousClose) : '—';
  exploreElements['detail-amount'].textContent = quote.amount ? compact.format(quote.amount) : '—';
  exploreElements['kline-loading'].hidden = true;
  const sourceStatus = detail.dataStatus === 'stale' ? '缓存数据' : detail.dataStatus === 'public' ? '公开净值' : '官方直连';
  exploreElements['detail-source'].innerHTML = `<strong>${escapeHtml(sourceStatus)} · ${escapeHtml(detail.klineSourceName)}</strong><br>
    K线更新：${beijingTime.format(new Date(detail.retrievedAt))} · <a href="${escapeHtml(detail.klineSourceUrl)}" target="_blank" rel="noreferrer">查看官方数据接口</a>
    ${detail.error ? `<br>${escapeHtml(detail.error)}` : ''}`;
  exploreState.selectedCandle = detail.klines.length - 1;
  updateSelectedCandle();
  drawKline();
  updateWatchButton();
}

function drawKline() {
  const detail = exploreState.detail;
  if (!detail?.klines?.length) return;
  const canvas = exploreElements['kline-canvas'];
  const bounds = canvas.getBoundingClientRect();
  const width = Math.max(320, bounds.width);
  const height = Math.max(300, bounds.height);
  const ratio = Math.min(2, window.devicePixelRatio || 1);
  canvas.width = Math.round(width * ratio);
  canvas.height = Math.round(height * ratio);
  const context = canvas.getContext('2d');
  context.setTransform(ratio, 0, 0, ratio, 0, 0);
  context.clearRect(0, 0, width, height);

  const data = detail.klines;
  const margin = { left: 12, right: 58, top: 16, bottom: 25 };
  const priceBottom = height * .72;
  const volumeTop = height * .79;
  const plotWidth = width - margin.left - margin.right;
  const priceHeight = priceBottom - margin.top;
  const volumeHeight = height - volumeTop - margin.bottom;
  const highest = Math.max(...data.map(item => Number(item.high)));
  const lowest = Math.min(...data.map(item => Number(item.low)));
  const pricePadding = (highest - lowest || highest * .01 || 1) * .06;
  const maxPrice = highest + pricePadding;
  const minPrice = lowest - pricePadding;
  const maxVolume = Math.max(...data.map(item => Number(item.volume)), 1);
  const step = plotWidth / data.length;
  const candleWidth = Math.max(1.2, Math.min(9, step * .62));
  const xFor = index => margin.left + step * index + step / 2;
  const yFor = value => margin.top + (maxPrice - Number(value)) / (maxPrice - minPrice) * priceHeight;

  context.font = '11px "Microsoft YaHei UI", sans-serif';
  context.textBaseline = 'middle';
  context.strokeStyle = '#e1e7ea';
  context.fillStyle = '#6a7c85';
  context.lineWidth = 1;
  for (let index = 0; index < 4; index++) {
    const ratioY = index / 3;
    const y = margin.top + ratioY * priceHeight;
    const value = maxPrice - ratioY * (maxPrice - minPrice);
    context.beginPath();
    context.moveTo(margin.left, Math.round(y) + .5);
    context.lineTo(width - margin.right, Math.round(y) + .5);
    context.stroke();
    context.fillText(number.format(value), width - margin.right + 6, y);
  }

  data.forEach((item, index) => {
    const open = Number(item.open), close = Number(item.close), high = Number(item.high), low = Number(item.low);
    const gain = close >= open;
    const color = gain ? '#c93a3a' : '#16805f';
    const x = xFor(index);
    const openY = yFor(open), closeY = yFor(close), highY = yFor(high), lowY = yFor(low);
    context.strokeStyle = color;
    context.fillStyle = color;
    context.beginPath();
    context.moveTo(Math.round(x) + .5, highY);
    context.lineTo(Math.round(x) + .5, lowY);
    context.stroke();
    const bodyTop = Math.min(openY, closeY);
    const bodyHeight = Math.max(1.4, Math.abs(openY - closeY));
    context.fillRect(x - candleWidth / 2, bodyTop, candleWidth, bodyHeight);
    const volumeHeightValue = Number(item.volume) / maxVolume * volumeHeight;
    context.globalAlpha = .62;
    context.fillRect(x - candleWidth / 2, volumeTop + volumeHeight - volumeHeightValue, candleWidth, volumeHeightValue);
    context.globalAlpha = 1;
  });

  context.strokeStyle = '#d4dde1';
  context.beginPath();
  context.moveTo(margin.left, volumeTop - 8);
  context.lineTo(width - margin.right, volumeTop - 8);
  context.stroke();
  context.fillStyle = '#6a7c85';
  context.fillText(`量 ${compact.format(maxVolume)}`, margin.left, volumeTop);

  const labelIndexes = [0, Math.floor((data.length - 1) / 2), data.length - 1];
  context.textBaseline = 'bottom';
  labelIndexes.forEach((dataIndex, labelIndex) => {
    context.textAlign = labelIndex === 0 ? 'left' : labelIndex === 2 ? 'right' : 'center';
    const point = data[dataIndex];
    context.fillText(String(point.date).slice(2), xFor(dataIndex), height - 5);
  });

  if (exploreState.selectedCandle >= 0) {
    const selectedX = xFor(exploreState.selectedCandle);
    context.setLineDash([4, 4]);
    context.strokeStyle = '#6f8791';
    context.beginPath();
    context.moveTo(selectedX, margin.top);
    context.lineTo(selectedX, height - margin.bottom);
    context.stroke();
    context.setLineDash([]);
  }
}

function updateSelectedCandle() {
  const point = exploreState.detail?.klines?.[exploreState.selectedCandle];
  if (!point) return;
  const change = Number(point.open) === 0 ? 0 : (Number(point.close) - Number(point.open)) / Number(point.open) * 100;
  exploreElements['kline-selected-summary'].innerHTML = `<strong>${escapeHtml(point.date)}</strong>　开 ${number.format(point.open)}　高 ${number.format(point.high)}　低 ${number.format(point.low)}　收 <span class="${signedClass(change)}">${number.format(point.close)}（${signed(change, '%')}）</span>　量 ${compact.format(point.volume)}`;
  exploreElements['kline-canvas'].setAttribute('aria-label', `${point.date}，开盘${point.open}，最高${point.high}，最低${point.low}，收盘${point.close}，成交量${point.volume}`);
}

function selectCandleFromPointer(event) {
  const data = exploreState.detail?.klines;
  if (!data?.length) return;
  const canvas = exploreElements['kline-canvas'];
  const bounds = canvas.getBoundingClientRect();
  const left = 12, right = 58;
  const plotWidth = bounds.width - left - right;
  const localX = Math.max(0, Math.min(plotWidth, event.clientX - bounds.left - left));
  exploreState.selectedCandle = Math.max(0, Math.min(data.length - 1, Math.floor(localX / plotWidth * data.length)));
  updateSelectedCandle();
  drawKline();
}

async function updateWatchButton() {
  if (!state.dashboard) await loadDashboard(true);
  const watched = state.dashboard?.quotes?.some(item => item.code === exploreState.detailCode);
  exploreElements['detail-watch-button'].textContent = watched ? '已在我的看板' : '加入我的看板';
  exploreElements['detail-watch-button'].disabled = Boolean(watched);
}

async function addDetailToWatchlist() {
  const quote = exploreState.detail?.quote;
  if (!quote) return;
  try {
    await api('/api/watchlist', { method: 'POST', body: JSON.stringify({ code: quote.code, market: quote.market, displayName: quote.name }) });
    await loadDashboard(true);
    await updateWatchButton();
    toast('已加入我的看板');
  } catch (error) { toast(error.message); }
}

function openDetailPositionDialog() {
  const quote = exploreState.detail?.quote;
  if (quote) openDashboardFundDialog('position', quote);
}

function restoreRoute() {
  const params = new URLSearchParams(location.hash.slice(1));
  const view = params.get('view') || 'explore';
  if (view === 'dashboard') {
    showAppView('dashboard', false);
    return;
  }
  if (view === 'research') {
    showAppView('research', false);
    return;
  }
  if (view === 'detail' && params.get('code') && params.get('market')) {
    openFundDetail(params.get('market'), params.get('code'), params.get('period') || 'day', false);
    return;
  }
  showAppView('explore', false);
  exploreElements['fund-search-home'].hidden = false;
  exploreElements['fund-detail-view'].hidden = true;
}

document.querySelectorAll('[data-app-view]').forEach(button => button.addEventListener('click', () => {
  if (button.dataset.appView === 'explore') {
    exploreElements['fund-search-home'].hidden = false;
    exploreElements['fund-detail-view'].hidden = true;
  }
  showAppView(button.dataset.appView);
}));
exploreElements['fund-search-input'].addEventListener('input', event => {
  clearTimeout(exploreState.searchTimer);
  exploreState.searchTimer = setTimeout(() => searchFunds(event.target.value), 320);
});
document.querySelectorAll('[data-topic]').forEach(button => button.addEventListener('click', () => {
  exploreElements['fund-search-input'].value = button.dataset.topic;
  searchFunds(button.dataset.topic);
}));
exploreElements['detail-back-button'].addEventListener('click', () => {
  exploreElements['fund-search-home'].hidden = false;
  exploreElements['fund-detail-view'].hidden = true;
  history.pushState(null, '', '#view=explore');
});
document.querySelectorAll('[data-period]').forEach(button => button.addEventListener('click', () => {
  if (button.dataset.period !== exploreState.period) openFundDetail(exploreState.detailMarket, exploreState.detailCode, button.dataset.period, true);
}));
exploreElements['kline-canvas'].addEventListener('pointermove', selectCandleFromPointer);
exploreElements['kline-canvas'].addEventListener('pointerdown', selectCandleFromPointer);
exploreElements['kline-canvas'].addEventListener('keydown', event => {
  const count = exploreState.detail?.klines?.length || 0;
  if (!count || !['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
  event.preventDefault();
  if (event.key === 'Home') exploreState.selectedCandle = 0;
  else if (event.key === 'End') exploreState.selectedCandle = count - 1;
  else exploreState.selectedCandle = Math.max(0, Math.min(count - 1, exploreState.selectedCandle + (event.key === 'ArrowLeft' ? -1 : 1)));
  updateSelectedCandle();
  drawKline();
});
exploreElements['detail-watch-button'].addEventListener('click', addDetailToWatchlist);
exploreElements['detail-research-button'].addEventListener('click', () => {
  const quote = exploreState.detail?.quote;
  if (quote && typeof openResearchForFund === 'function') openResearchForFund(quote.market, quote.code, quote.name);
});
exploreElements['detail-position-button'].addEventListener('click', openDetailPositionDialog);
new ResizeObserver(() => { if (exploreState.detail) drawKline(); }).observe(exploreElements['kline-canvas']);
window.addEventListener('popstate', restoreRoute);

restoreRoute();
searchFunds('');
