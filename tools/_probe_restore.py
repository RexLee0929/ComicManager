"""Regression: isolated EPUB/CBZ, real API writes, preview, rescan and repack."""
import argparse
import hashlib
import html
import json
import os
import shutil
import socket
import subprocess
import tempfile
import threading
import time
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

ROOT = Path(__file__).resolve().parents[1]
DATE = ('Year', 'Month', 'Day')
NEW = ('2010', '06', '26')
EMPTY = ('', '', '')
IMAGE = b'\xff\xd8\xff\xd9'
ARTBOOK = 'EVA原画集'
ARTBOOK_STEM = '新世紀エヴァンゲリオン原画集'
ARTBOOK_VOLUMES = [('6157', '2000-10-14'), ('6153', '2000-12-14'), ('6158', '2001-03-30')]


def bundle(path, xml='', epub=False, pictures=True):
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, 'w') as z:
        if epub:
            z.writestr('book.opf', xml)
            for i in range(1, 4):
                z.writestr(f'p{i}.xhtml', f'<html><body><img src="{i:03}.jpg"/></body></html>')
        elif xml:
            z.writestr('ComicInfo.xml', xml)
        if pictures:
            for i in range(1, 4 if epub else 2):
                z.writestr(f'{i:03}.jpg', IMAGE)


def raw(path):
    with zipfile.ZipFile(path) as z:
        assert all(z.read(n) == IMAGE for n in z.namelist() if n.endswith('.jpg'))
        return z.read('ComicInfo.xml').decode('utf-8-sig')


def check_date(root, want):
    assert tuple(root.findtext(k, '') for k in DATE) == want, ET.tostring(root, encoding='unicode')
    assert all(bool(v) == (root.find(k) is not None) for k, v in zip(DATE, want))


def digest(path):
    return hashlib.sha256(path.read_bytes()).digest()


def free_port():
    for port in range(8765, 8805):
        with socket.socket() as s:
            if s.connect_ex(('127.0.0.1', port)) != 0:
                return port
    raise AssertionError('no free test port')


def browser_check(page, work, art_after):
    chrome = shutil.which('chrome') or Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe'
    assert Path(chrome).is_file(), 'Chrome required for the embedded UI regression'
    fixture = r'''<script>
window.addEventListener('load', () => setTimeout(async () => {
  const report = document.createElement('pre'); report.id = 'restoreResult';
  const check = (v, msg) => { if (!v) throw new Error(msg); };
  try {
    const make = (dir, count) => ({dir, name:dir, hasMeta:true, locked:true,
      existing:{series:dir, year:'2010', month:'06', day:'26', summary:'scraped', locked:'true', multiVolume:'true'},
      files:Array.from({length:count}, (_,i) => ({path:dir+'/v'+i+'.cbz', name:'v'+i+'.cbz',
        label:'V0'+i, volume:String(i+1), year:'2010', month:'06', day:'26', summary:'current'}))});
    let disk = [make('A', 2), make('B', 1)];
    const clone = o => JSON.parse(JSON.stringify(o));
    const dates = f => [f.year || '', f.month || '', f.day || ''].join('/');
    const status = (err=0) => ({running:false, phase:'完成', done:1, total:1, err, ok:err?0:1, skip:0, log:[]});
    let orig = {meta:{series:'A', year:'1998', month:'07', day:'09'}, file:'v0.cbz', files:[
      {path:'a\\V0.CBZ', volume:'1', year:'', month:'', day:'', summary:''},
      {path:'A/v1.cbz', volume:'2', year:'1998', month:'07', day:'09'}]};
    let sent, release, volumeRequest, releaseVolume, fetchRequest;
    const vol1 = {volume:'1', url:'https://bgm.tv/subject/183322', gtin:'9784048544948', date:'2010-06-26'};
    const vol2 = {volume:'2', url:'https://bgm.tv/subject/183323', gtin:'9784048545907', date:'2011-01-26'};
    const artTitle = '新世紀エヴァンゲリオン原画集 第1巻';
    const artRows = [3, 2, 1].map(i => ({volume:String(i), title:'新世紀エヴァンゲリオン原画集 第'+i+'巻'}));
    const volumeLogs = [];
    const writeRequests = [];
    const candidate = {title:'Independent volume', gtin:'9784048544948', date:'2012-04', summary:'Bangumi volume summary'};
    let state = status();
    window.fetch = async (u,o) => {
      const b = o && o.body ? JSON.parse(o.body) : {};
      let j = {};
      if (u === '/api/scrape/scan') j = {series:clone(disk), files:3};
      if (u === '/api/scrape/original') j = orig;
      if (u === '/api/log') { volumeLogs.push(...b.lines); j = {ok:true}; }
      if (u === '/api/scrape/status') j = {...state, log:volumeLogs.map((line, i) => {
        const [kind, ...words] = line.split('\t');
        return {seq:i+1, t:'12:00', l:({'系列':'group', '单册':'volume', '跳过':'s'})[kind], m:words.join('\t')};
      })};
      if (u === '/api/scrape/preview'){ sent = b; j = {xml:'<ComicInfo/>'}; }
      if (u === '/api/scrape/write'){ writeRequests.push(b); j = {err:'stop-test'}; }
      if (u === '/api/scrape/fetch-volume-link'){
        volumeRequest = b;
        if (b.link.endsWith('/910002')) await new Promise(resolve => { releaseVolume = resolve; });
        j = b.link.endsWith('/910001') ? {...candidate, summary:''} : candidate;
      }
      if (u === '/api/scrape/fetch'){
        fetchRequest = b;
        if (b.id === 'pending') await new Promise(resolve => { release = resolve; });
        j = {meta:{series:'Scraped', bangumiId:'186980', year:'2010', month:'06', day:'26'}, volumes:[vol2, vol1]};
        if (b.id === '25447') j = {meta:{series:artTitle, kxxId:'25447'}};
        if (b.id === '6157') j = {meta:{series:artTitle, seriesOriginal:artTitle, bangumiId:'6157'}};
      }
      if (u === '/api/scrape/volumes') j = {ok:true, items:b.id === '6157' ? artRows : [vol2, vol1]};
      return {json:async () => j};
    };
    await loadCfg();
    scanSources = () => ['test'];
    PAGE = 'scrape';
    await doScan(true); selectFile(0);
    await restoreOriginal(); $('confirmOk').click();
    check($('f_fyear').value === '' && $('f_fmonth').value === '' && $('f_fday').value === '', 'blank rollback in form');
    check(CUR.year === '2010' && META.year === '1998' && META.locked === 'true' && META.multiVolume === 'true', 'baseline and flags');
    selectFile(1);
    check($('f_fyear').value === '1998' && $('f_fmonth').value === '07' && $('f_fday').value === '09', 'full rollback in form');
    selectSeries(1); selectSeries(0); selectFile(0);
    check(!RESTORES.A && !APPLIED.A && !EDITS.A && META.summary === 'scraped' && dates(SERIES[0].files[0]) === '2010/06/26', 'switch discards both layers of pending rollback');
    await restoreOriginal(); $('confirmOk').click(); editTab('diff');
    check(FILES0['A/v0.cbz'].year === '2010' && dates(SERIES[0].files[0]) === '//', 'rollback does not replace disk baseline');
    await previewOne(SERIES[0], META, SERIES[0].files[0]);
    check(dates(sent.meta) === '//' && sent.restore, 'preview must not inherit series date');
    $('stVolumeTitle').checked = true;
    applyScrapedFileDefaults(SERIES[0], META);
    await previewOne(SERIES[0], META, SERIES[0].files[0]);
    check(!sent.meta.title && sent.restore, 'volume title option leaves rollback unchanged');
    $('stVolumeTitle').checked = false;
    const first = buildJob(SERIES[0], META, 0);
    check(first.files.length === 1 && first.files[0].dateOverride && !first.seriesAssets, 'first rollback scope');
    state = status(1); SC_WRITE = {jobs:[first], single:true};
    await pollScrape();
    check(RESTORES.A.paths.size === 2 && APPLIED.A && dates(FILES0['A/v0.cbz']) === '2010/06/26', 'failed write preserves rollback');
    Object.assign(disk[0].files[0], {year:'', month:'', day:'', summary:''});
    state = status(); SC_WRITE = {jobs:[first], single:true};
    await pollScrape();
    check(FILE === 0 && SCOPE === 'file' && ETAB === 'diff', 'preserve book, tab and comparison after scan');
    const last = buildJob(SERIES[0], META, null);
    check(last.files.length === 1 && last.files[0].path === 'A/v1.cbz' && last.seriesAssets, 'last rollback also writes sidecar');
    Object.assign(disk[0].files[1], last.files[0]); Object.assign(disk[0].existing, orig.meta);
    SC_WRITE = {jobs:[last], single:false}; await pollScrape();
    check(!RESTORES.A && !APPLIED.A && !Object.keys(fileEdits(SERIES[0], SERIES[0].files[0])).length, 'clear completed draft');
    orig.files = orig.files.slice(0, 1);
    await restoreOriginal(); $('confirmOk').click();
    const partial = buildJob(SERIES[0], META, null);
    check(partial.files.length === 1 && !partial.seriesAssets, 'missing snapshot excluded from group rollback');
    loadExisting(); check(!RESTORES.A && !APPLIED.A, 'cancel rollback');

    const det = make('Detective', 2);
    det.existing = {series:'Detective', summary:'saved'};
    Object.assign(det.files[0], {year:'2010', month:'06', day:'26', title:'EVA:碇真嗣侦探日记 - 卷01', localTitle:''});
    Object.assign(det.files[1], {year:'', month:'', day:'', title:'EVA:碇真嗣侦探日记 - 卷02', localTitle:''});
    det.files.reverse();
    const specials = make('Specials', 2);
    ['外传01-10', '增刊+番外+序章'].forEach((title, i) => Object.assign(specials.files[i], {
      title:'EVA:碇真嗣育成计划 - '+title, localTitle:title, format:'Special', label:'SP0'+(i+1)
    }));
    disk = [det, make('B', 1), specials];
    await doScan();
    selectSeries(2); selectFile(1);
    check($('f_title').value === '增刊+番外+序章', 'local special title recognized with setting off');
    check(buildJob(SERIES[2], META, null).files.map(f => f.title).join('/') === '外传01-10/增刊+番外+序章', 'special titles are used when writing');
    selectSeries(0); selectFile(0);
    const s = SERIES[0], [v2, v1] = s.files;
    const savedFiles = JSON.stringify(s.files);
    check(!$('searchSeriesOnly').checked, 'series-only defaults off');
    check(await fetchEntry({source:'bangumi', id:'186980'}, true, false, false, true) === 'ok', 'series-only search result');
    check(!fetchRequest.volumes && JSON.stringify(s.files) === savedFiles, 'series-only skips volume requests and draft changes');
    await previewOne(s, META, v2);
    check(sent.seriesOnly && sent.filePath === v2.path && buildJob(s, META, null).files.every(f => Object.keys(f).length === 1), 'series-only preview/write scope');
    loadExisting();
    selectFile(1);
    const seriesBefore = JSON.stringify(META), v2Before = JSON.stringify(v2);
    $('f_fweb').value = 'https://bgm.tv/subject/910001';
    const v1TitleBefore = v1.title;
    await fetchCurrentVolume();
    check(!('volume' in volumeRequest) && String(volumeRequest.link || '').indexOf('/subject/910001') >= 0
          && v1.title === v1TitleBefore && TITLE_PREVIEW && TITLE_PREVIEW.title === 'Independent volume' && !$('titlePreview').hidden
          && dates(v1) === '2012/04/' && v1.summary === 'current',
          'direct current-volume draft: title previewed, partial date and missing summary preserved');
    check($('f_title').value !== 'Independent volume', 'fetched title does not overwrite the title input');
    applyTitlePreview();
    check(v1.title === 'Independent volume' && $('f_title').value === 'Independent volume' && $('titlePreview').hidden,
          'only clicking the preview button replaces the volume title');
    check(JSON.stringify(v2) === v2Before && JSON.stringify(META) === seriesBefore, 'direct fetch never touches sibling or series');
    $('f_fweb').value = 'https://bgm.tv/subject/910002';
    const pendingBook = fetchCurrentVolume();
    selectFile(0); selectFile(1);
    v1.title = 'Keep after navigation';
    releaseVolume(); await pendingBook;
    check(v1.title === 'Keep after navigation', 'navigation invalidates delayed volume response even after returning');
    go('scrape'); scopeTab('file');
    const fetchButton = $('btnFetchVolume');
    const linkLabel = fetchButton.closest('.fld').querySelector('label');
    check(linkLabel && linkLabel.textContent.includes('单册链接') && fetchButton.compareDocumentPosition($('f_fweb')) & Node.DOCUMENT_POSITION_FOLLOWING,
      'fetch button belongs to the volume link header above its input');
    const titleBox = linkLabel.getBoundingClientRect(), buttonBox = fetchButton.getBoundingClientRect();
    check(buttonBox.width > 0 && buttonBox.left > titleBox.left && buttonBox.top < titleBox.bottom && titleBox.top < buttonBox.bottom,
      'fetch button is to the right of the title on the same row');
    const fields = ['f_title','f_gtin','f_fsummary','f_fyear','f_fmonth','f_fday'];
    const values = () => fields.map(id => $(id).value);
    const edit = vals => fields.forEach((id, i) => { $(id).value = vals[i]; });
    const manual = ['手填标题','9784048545907','手填简介','2020','11','09'];
    $('f_fweb').value = 'https://bgm.tv/subject/910003';
    edit(manual); readForm();
    const logAt = volumeLogs.length;
    await fetchCurrentVolume();
    check(values().join('|') === manual.join('|'), 'explicit volume fetch preserves all nonempty manual fields');
    await pollScrape();
    const logText = volumeLogs.slice(logAt).join('\n');
    check(volumeLogs.slice(logAt).some(line => line.startsWith('命中\t')), 'direct fetch reports its volume');
    check([candidate.title, candidate.gtin, candidate.summary, candidate.date].every(value =>
      logText.includes(value) && $('scLog').textContent.includes(value))
      && logText.includes('已保留手填值') && logText.includes('清空'),
      'title preview, kept manual values and clearing hints reach the scrape log');
    check(TITLE_PREVIEW && TITLE_PREVIEW.title === candidate.title && !$('titlePreview').hidden
          && $('titlePreviewText').textContent === candidate.title, 'title preview remains below the title input');
    edit(fields.map(() => '')); readForm();
    await fetchCurrentVolume();
    check(values().join('|') === ['','9784048544948',candidate.summary,'2012','04',''].join('|'),
      'explicit volume fetch fills cleared non-title fields');
    applyTitlePreview();
    check(values().join('|') === [candidate.title,candidate.gtin,candidate.summary,'2012','04',''].join('|'),
      'preview button fills the cleared title');
    check(JSON.stringify(v2) === v2Before && JSON.stringify(META) === seriesBefore, 'refetch never touches sibling or series');
    loadExisting(); selectFile(0);
    const toggle = () => $('stVolumeTitle').click();
    check(!$('stVolumeTitle').checked && !getCfg().volume_title_fallback && !$('f_title').value, 'volume title defaults off for old configs');
    toggle();
    check(getCfg().volume_title_fallback && $('f_title').value === '卷 02', 'toggling fills title before any scrape');
    readForm();
    check(!FILE_TITLE_INPUTS.has(v2.path) && v2.title === FILES0[v2.path].title, 'immediate title does not mutate disk baseline or become manual');
    await previewOne(s, META, v2);
    check(sent.meta.title === '卷 02' && buildJob(s, META, null).files.map(f => f.title).join('/') === '卷 02/卷 01', 'preview and write use each volume as its title');
    editTab('diff');
    check($('diffBody').textContent.includes('卷 02'), 'diff includes immediate title');
    toggle();
    check(!$('f_title').value && !$('diffBody').textContent.includes('卷 02'), 'turning off removes immediate title from form and diff');
    toggle();
    check(!volumeTitle({volume:'1', format:'Special'}) && !volumeTitle({number:'1'}) && !volumeTitle({volume:'0'}), 'skip specials, chapter-only and volume zero');
    $('f_volume').value = '12'; readForm();
    check($('f_title').value === '卷 12', 'editing the volume updates the fallback immediately');
    $('f_volume').value = '2'; readForm();
    vol1.summary = '第 1 卷简介';
    vol2.summary = '第 2 卷简介';
    vol2.title = '来源提供的单册标题';
    check((await fetchEntry({source:'bangumi', id:'186980'}, true)) === 'ok', 'regular volume scrape');
    check(dates(v1) === '2010/06/26' && dates(v2) === '2011/01/26', 'match dates by volume, not list position');
    check($('f_title').value === vol2.title && fileTitle(s, v1) === '卷 01', 'scraped title replaces fallback, unmatched volume keeps fallback');
    await previewOne(s, META, v2);
    check(sent.meta.title === vol2.title && buildJob(s, META, 0).files[0].title === vol2.title, 'source title reaches both preview and write');
    check(v1.summary === vol1.summary && $('f_fsummary').value === vol2.summary && sent.meta.summary === vol2.summary, 'volume summaries match by volume and reach preview');
    $('f_fsummary').value = ''; readForm();
    applyVolumeIsbns(s, [vol2]);
    await previewOne(s, META, v2);
    check(sent.meta.summary === '' && buildJob(s, META, 0).files[0].summaryOverride, 'explicitly cleared summary is not overwritten or inherited');
    $('f_title').value = ''; readForm();
    applyVolumeIsbns(s, [vol2]);
    check(!fileTitle(s, v2) && fileTitle(s, v1) === '卷 01', 'explicitly cleared title stays empty');
    toggle();
    check(!fileTitle(s, v1) && !fileTitle(s, v2) && FILES0[v2.path].title.endsWith('卷02'), 'toggling off leaves raw title intact');
    selectFile(0); $('f_fyear').value = '2014'; $('f_title').value = '真正的单册副标题';
    selectFile(1); selectFile(0);
    check($('f_fyear').value === '2014', 'volume navigation retains manual date draft');
    applyVolumeIsbns(s, [vol2]);
    applyScrapedFileDefaults(s, META);
    check(v2.year === '2014' && v2.title === '真正的单册副标题', 'scrape preserves manual date and subtitle drafts');
    selectSeries(1); selectSeries(0);
    check(META.summary === 'saved' && !APPLIED.Detective && !EDITS.Detective && dates(v2) === '//' && !v2.gtin, 'series navigation discards both draft layers');
    applyVolumeIsbns(s, [vol1]);
    applySeriesDateToFiles(s, {year:'2010', month:'06', day:'26'});
    await previewOne(s, {series:'Detective', year:'2010', month:'06', day:'26'}, v2);
    check(dates(sent.meta) === '//' && buildJob(s, {year:'2010'}, null).files[0].dateOverride, 'missing volume date must not inherit in preview or write');
    check(await fillRelatedVolumes(s, {bangumiId:'186980', series:'Detective'}) > 0 && dates(v2) === '2011/01/26', 'related volumes match by number');
    loadExisting();
    const pending = fetchEntry({source:'bangumi', id:'pending'}, true);
    selectSeries(1); selectSeries(0); release();
    check((await pending) === 'blocked' && dates(v2) === '//' && META.summary === 'saved', 'late response cannot resurrect discarded drafts');

    const art = make('EVA原画集', 3);
    Object.assign(art.existing, {series:artTitle, kxxId:'25447', bangumiId:'6157'});
    Object.assign(art.files[0], {title:artTitle, localTitle:artTitle});
    Object.assign(art.files[1], {title:'', localTitle:''});
    disk = [art];
    await doScan();
    selectFile(0);
    const artSet = SERIES[0];
    check($('f_title').value === artTitle, 'combined scan does not hide the first volume title');
    check((await fetchEntry({source:'bangumi', id:'6157'}, true)) === 'ok' && META.series === artTitle, 'manual entry uses combined scrape');
    check(artSet.files.map(f => f.title).join('/') === artRows.slice().reverse().map(v => v.title).join('/'), 'all three titles match by volume, not result order');
    await previewOne(artSet, META, artSet.files[0]);
    check(sent.meta.title === artTitle && buildJob(artSet, META, null).files[0].title === artTitle, 'combined preview and write keep the first title');
    // A blank file must also be able to recover from Bangumi when the merged series name equals the volume title.
    disk[0].files[0].title = disk[0].files[0].localTitle = '';
    await doScan(); selectFile(0);
    check((await fetchEntry({source:'bangumi', id:'6157'}, true)) === 'ok' && $('f_title').value === artTitle, 'first title is restored by a fresh combined scrape');

    // Use the actual API scan response after writing the three volumes, not a synthesized localTitle.
    disk = [__ART_AFTER__, make('B', 1)];
    await doScan();
    selectSeries(1); selectSeries(0); selectFile(0);
    editTab('diff');
    check(!$('diffBody').textContent.includes('单册标题'), 'reselecting the written series does not invent title changes');
    check(buildJob(SERIES[0], META, null).files.map(f => f.title).join('/') === artRows.slice().reverse().map(v => v.title).join('/'), 'reselecting preserves all three written titles');

    const chips = () => [...$('fileChips').querySelectorAll('.chip')];
    const press = (key, target = document.activeElement) => target.dispatchEvent(new KeyboardEvent('keydown', {key, bubbles:true, cancelable:true}));
    go('scrape'); scopeTab('file');
    chips()[0].focus();
    press('ArrowLeft');
    check(FILE === 0, 'left on the first volume never selects the old group slot');
    press('ArrowRight');
    check(FILE === 1 && document.activeElement === chips()[1], 'arrow moves selection and focus to the second volume');
    press('ArrowRight'); press('ArrowRight');
    check(FILE === 2 && document.activeElement === chips()[2], 'right reaches and stops on the last volume');
    chips()[0].focus(); press('Enter');
    check(FILE === 0 && document.activeElement === chips()[0], 'Enter selects the focused chip by its actual index');
    chips()[2].focus(); press(' ');
    check(FILE === 2, 'space also selects the last chip');
    chips()[2].blur(); press('ArrowLeft', document.body);
    check(FILE === 1 && !chips().includes(document.activeElement), 'global arrow shortcut moves without stealing chip focus');
    $('f_title').focus(); press('ArrowLeft');
    check(FILE === 1, 'arrows in the title input still move the cursor, not the volume');
    const bar = $('fileChips');
    bar.style.width = '1px';
    check(chips()[1].offsetTop > chips()[0].offsetTop && chips()[2].offsetTop > chips()[1].offsetTop, 'chip fixture wraps into three rows');
    chips()[1].focus(); press('ArrowDown');
    check(FILE === 2 && document.activeElement === chips()[2], 'down reaches the last wrapped row');
    press('ArrowUp');
    check(FILE === 1, 'up returns to the preceding row');

    const tpl = '{prefix}{seq}';
    check(renRender(tpl, {}, 'V04', '4', '9', '') === 'V04', 'regular rename uses Volume rather than Number');
    check(renRender(tpl, {}, 'SP01', '0', '7', '') === 'SP07', 'special rename uses Number rather than zero Volume');
    check(renRender(tpl, {}, 'SP02', '0', '', '') === 'SP02', 'special with empty Number falls back to the label');
    check(renRender('{prefix}{SEQ:3}', {}, 'SP01', '0', '7', '') === 'SP007', 'rename padding and case-insensitive token');
    check(renRender('{prefix}{id}', {}, 'SP01', '0', '7', '') === 'SP00', 'old rename template keeps its semantics');
    const sample = make('Rename test', 2);
    Object.assign(sample.files[0], {label:'V04', volume:'4', number:'9'});
    Object.assign(sample.files[1], {label:'SP01', volume:'0', number:'7', format:'Special'});
    disk = [sample]; await doScan();
    $('renFileTpl').value = tpl;
    fillRenPickers(); $('renPickFile').value = '1'; renderRenTokens();
    const seqRow = Array.from($('renTokBody').rows).find(r => r.cells[0].textContent === '{seq}');
    check(seqRow && seqRow.cells[1].textContent === '07' && $('renTplResult').textContent.includes('SP07.cbz'), 'settings show seq and the live filename for the selected special');
    // 收藏完整度：默认值、表单位置、缺失列表标签、对比与写入载荷
    const comp = make('Completeness', 1);
    comp.existing.completeness = '缺正卷';
    disk = [make('Complete', 1), comp];
    await doScan();
    selectSeries(0);
    await applySeriesOnly();
    check(writeRequests.length === 0 && $('toast').textContent.indexOf('无需应用') >= 0,
      'series-only blocks when series metadata is unchanged');
    await applySeries(true);
    check(writeRequests.length === 0 && $('toast').textContent.indexOf('无需应用') >= 0,
      'apply-one blocks when this volume and series metadata are unchanged');
    await writeGroup();
    check(writeRequests.length === 0 && $('toast').textContent.indexOf('无需应用') >= 0,
      'apply-all blocks when nothing changed');
    COVER_PENDING[SERIES[0].dir] = {token:'tok', url:String(META.coverUrl || '')};
    check(pendingSummary(SERIES[0], META, null, true).any
      && !pendingSummary(SERIES[0], META, null, false).any,
      'pending cover only counts for actions that commit it');
    delete COVER_PENDING[SERIES[0].dir];
    check($('f_completeness').value === '完整', 'completeness defaults to 完整');
    check(!$('seriesList').querySelectorAll('.srow')[0].querySelector('.pill.miss'), 'complete series has no missing badge');
    check($('f_language').compareDocumentPosition($('f_completeness')) & Node.DOCUMENT_POSITION_FOLLOWING,
      'completeness field follows language');
    selectSeries(1);
    check($('f_completeness').value === '缺正卷', 'completeness loaded from metadata');
    check([...$('seriesList').querySelectorAll('.pill.miss')].some(e => e.textContent === '缺正卷'),
      'missing completeness shown as list badge');
    $('f_completeness').value = '正卷和番外都缺';
    $('f_completeness').dispatchEvent(new Event('change', {bubbles:true}));
    check(readForm().completeness === '正卷和番外都缺', 'changing completeness updates metadata');
    check(buildJob(SERIES[1], readForm(), null).meta.completeness === '正卷和番外都缺',
      'write job carries completeness');
    await applySeriesOnly();
    check(writeRequests.length === 1 && writeRequests[0].jobs.length === 1
      && writeRequests[0].jobs[0].seriesOnly && writeRequests[0].jobs[0].meta.completeness === '正卷和番外都缺',
      'series-only with a real change reaches the write API');
    await applySeries(true);
    check(writeRequests.length === 1 && $('toast').textContent.indexOf('无需应用') >= 0,
      'apply-one ignores series-only changes even on a single-book series');
    await writeGroup();
    check(writeRequests.length === 2 && writeRequests[1].jobs.length === 1
      && writeRequests[1].jobs[0].seriesOnly
      && writeRequests[1].jobs[0].files.every(f => Object.keys(f).length === 1),
      'apply-all with only series changes writes series metadata without volume fields');
    editTab('diff');
    check($('diffBody').textContent.includes('收藏完整度') && $('diffBody').textContent.includes('正卷和番外都缺'),
      'diff includes completeness');
    check((await fetchEntry({source:'bangumi', id:'186980'}, true)) === 'ok'
      && META.completeness === '正卷和番外都缺' && $('f_completeness').value === '正卷和番外都缺',
      'scrape preserves manual completeness');
    // 应用全部只写有单册级改动的册
    const multi = make('ApplyChanged', 3);
    disk = [multi];
    await doScan();
    const applySet = SERIES[0];
    applySet.files[1].title = '只改第二册';
    const beforeWrites = writeRequests.length;
    await writeGroup();
    check(writeRequests.length === beforeWrites, 'first apply-all click only arms the button');
    await writeGroup();
    const sentJob = writeRequests.length === beforeWrites + 1 ? writeRequests[beforeWrites].jobs[0] : null;
    check(sentJob && sentJob.files.length === 1 && sentJob.files[0].path === applySet.files[1].path
      && sentJob.files[0].title === '只改第二册' && sentJob.partial === true,
      'apply-all writes only the modified volume');
    // 系列字段 + 两册标题同时改：改过的册整册写入，未改动的册带 seriesOnly 只同步系列字段
    await doScan();
    const mixSet = SERIES[0];
    $('f_publisher').value = 'NewPub';
    mixSet.files[1].title = '改二';
    mixSet.files[2].title = '改三';
    const mixAt = writeRequests.length;
    await writeGroup();
    await writeGroup();
    const mixJob = writeRequests.length === mixAt + 1 ? writeRequests[mixAt].jobs[0] : null;
    check(mixJob && mixJob.files.length === 3 && mixJob.partial === true && mixJob.meta.publisher === 'NewPub'
      && mixJob.files[0].seriesOnly === true && !('title' in mixJob.files[0])
      && mixJob.files[1].title === '改二' && !mixJob.files[1].seriesOnly
      && mixJob.files[2].title === '改三' && !mixJob.files[2].seriesOnly,
      'apply-all syncs series fields to untouched volumes via seriesOnly while writing changed volumes');
    // 2.2.6 号位规则：普通 + 不写 Number 清空话号；SP 卷号固定 0；OneShot 全空；TPB 可手填
    const fmtSet = make('Formats', 4);
    Object.assign(fmtSet.files[0], {label:'V01', volume:'3', number:'7', format:''});
    Object.assign(fmtSet.files[1], {label:'SP01', volume:'3', number:'7', format:'Special'});
    Object.assign(fmtSet.files[2], {label:'V02', volume:'2', number:'9', format:'One-Shot'});
    Object.assign(fmtSet.files[3], {label:'V03', volume:'5', number:'11', format:'TPB'});
    disk = [fmtSet];
    await doScan();
    selectSeries(0);
    selectFile(0);
    check($('stSkipNum').checked && $('f_format').value === '' && $('f_number').value === ''
      && $('f_number').disabled && !$('f_volume').disabled, 'normal + skipNumber clears and disables number only');
    check(SERIES[0].files[0].number === '7' && buildJob(SERIES[0], readForm(), 0).files[0].number === '7',
      'normal skipNumber keeps model number so it can be restored later');
    selectFile(1);
    check($('f_volume').value === '0' && $('f_volume').disabled
      && !$('f_number').disabled && $('f_number').value === '7', 'SP fills volume 0 disabled and keeps number editable');
    selectFile(2);
    check($('f_volume').value === '' && $('f_number').value === ''
      && $('f_volume').disabled && $('f_number').disabled, 'OneShot clears and disables volume and number');
    selectFile(3);
    check($('f_volume').value === '5' && $('f_number').value === '11'
      && !$('f_volume').disabled && !$('f_number').disabled, 'TPB keeps both values manually editable');
    $('stSkipNum').checked = false;
    selectFile(0);
    check($('f_number').value === '7' && !$('f_number').disabled, 'turning skipNumber off restores the model number');
    $('stSkipNum').checked = true;
    const savedFmt = $('f_format').value;
    selectFile(1);
    $('f_format').value = 'TPB';
    $('f_format').dispatchEvent(new Event('change', {bubbles:true}));
    check($('f_volume').value === '' && $('f_number').value === '' && !$('f_volume').disabled && !$('f_number').disabled,
      'switching to TPB clears auto numbers and forces manual entry');
    $('f_format').value = 'One-Shot';
    $('f_format').dispatchEvent(new Event('change', {bubbles:true}));
    check($('f_volume').value === '' && $('f_number').value === '' && $('f_volume').disabled && $('f_number').disabled,
      'switching to One-Shot clears and locks both fields');
    $('f_format').value = 'Special';
    $('f_format').dispatchEvent(new Event('change', {bubbles:true}));
    check($('f_volume').value === '0' && $('f_volume').disabled, 'switching to SP shows volume 0 live');
    $('f_number').value = '12'; $('f_number').dispatchEvent(new Event('input', {bubbles:true}));
    check(SERIES[0].files[1].number === '12', 'SP number remains editable and persists to model');
    selectFile(0);
    $('stSkipNum').checked = false; $('stSkipNum').dispatchEvent(new Event('change', {bubbles:true}));
    check($('f_number').value === '7' && !$('f_number').disabled, 'toggling skipNumber off restores visible number immediately');
    $('stSkipNum').checked = true; $('stSkipNum').dispatchEvent(new Event('change', {bubbles:true}));
    report.textContent = 'PASS';
  } catch (e) { report.textContent = e.stack || String(e); }
  document.body.appendChild(report);
}, 250));
</script>'''
    fixture = fixture.replace('__ART_AFTER__', json.dumps(art_after).replace('<', r'\u003c'))
    page = page.replace('</body>', fixture + '</body>', 1)
    target = work / 'embedded-test.html'
    target.write_text(page, encoding='utf-8')
    out = subprocess.run([str(chrome), '--headless=new', '--disable-gpu', '--disable-background-networking',
                          '--user-data-dir=' + str(work / 'headless-profile'), '--virtual-time-budget=9500',
                          '--dump-dom', target.as_uri()], capture_output=True, timeout=40, check=True)
    dom = out.stdout.decode('utf-8', 'replace')
    marker = '<pre id="restoreResult">'
    assert marker in dom, 'embedded UI fixture did not finish'
    result = html.unescape(dom.split(marker, 1)[1].split('</pre>', 1)[0])
    assert result == 'PASS', result
    print('PASS: embedded UI rollback, switching, preview payload, failed/successful rescan and scope')


def check_artbook_volumes(items):
    expected = [(str(i), f'{ARTBOOK_STEM} 第{i}巻', sid, date)
                for i, (sid, date) in enumerate(ARTBOOK_VOLUMES, 1)]
    assert [(v['volume'], v['title'], v['url'].rsplit('/', 1)[-1], v['date']) for v in items] == expected, items


def station_match_check(call):
    station = 'EVA新世紀福音戰士 劇場版 破 Evangelion 2.0 分鏡集'
    series = '新世纪福音战士'
    queries = []
    artbooks = {sid: (i, f'{ARTBOOK_STEM} 第{i}巻', date)
                for i, (sid, date) in enumerate(ARTBOOK_VOLUMES, 1)}

    class Sources(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            url = urlsplit(self.path)
            sid = url.path.split('/')[3] if url.path.startswith('/v0/subjects/') else ''
            if sid in ('910001', '910002'):
                data = json.dumps(dict(id=int(sid), type=1,
                    name='Independent volume' + (' 第1巻' if sid.endswith('1') else ''),
                    date='2012-04' if sid.endswith('1') else '', summary='Book summary' if sid.endswith('1') else '',
                    infobox=[dict(key='ISBN-13', value='9784048544948')] if sid.endswith('1') else []))
            elif sid in artbooks:
                volume, title, date = artbooks[sid]
                if url.path.endswith('/subjects'):
                    data = json.dumps([dict(id=int(key), type=1, relation='前传' if i < volume else '续集', name=name)
                                       for key, (i, name, _) in artbooks.items() if abs(i - volume) == 1])
                else:
                    data = json.dumps(dict(name=title, name_cn='', date=date, type=1))
            elif url.path == '/v0/subjects/186980/subjects':
                data = json.dumps([
                    dict(id=183322, type=1, relation='单行本', name=series + ' (01)'),
                    dict(id=183323, type=1, relation='单行本', name=series + ' - 归途 (02)')])
            elif url.path.startswith('/v0/subjects/'):
                data = json.dumps(dict(name=series, name_cn=series, date='2010-06-26',
                                       infobox=[dict(key='ISBN', value='9784048544948')]))
            elif url.path == '/list.php':
                term = parse_qs(url.query).get('s', [''])[0]
                queries.append(term)
                candidates = [('10165', series)]
                if term in (station, station + ' A', station + ' B'):
                    candidates.append(('6179bf', term))
                    if term.endswith(' B'):
                        candidates.append(('6179be', term))
                data = '\n'.join('disp_divinfo(' + ','.join(json.dumps(v, ensure_ascii=False) for v in
                    ['div_info_1', f'/c/{key}.htm', '', '', '', '', '', '', '', name, '', '', '']) + ');'
                    for key, name in candidates)
            else:
                name = station if url.path == '/c/6179bf.htm' else series
                data = f'<font class="text_bglight_big">{name}</font>最後出版：2023-08-09<br>'
            content = data.encode('utf-8')
            self.send_response(200)
            self.send_header('Content-Type', 'text/html; charset=utf-8')
            self.send_header('Content-Length', str(len(content)))
            self.end_headers()
            self.wfile.write(content)

    with ThreadingHTTPServer(('127.0.0.1', 0), Sources) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        base = f'http://127.0.0.1:{server.server_port}'
        cfg = call('config')['cfg']
        try:
            assert call('config', dict(cfg, kxx_base=base, kxx_cookie='fixture=1', bangumi_api_base=base,
                                       bangumi_web_base=base, lang_priority=['zh-Hans', 'zh-Hant']))['ok']
            one = 'https://bgm.tv/subject/910001'
            assert call('scrape/fetch-volume-link', dict(link=one, volume='01')) == dict(
                title='Independent volume 第1巻', gtin='9784048544948', date='2012-04', summary='Book summary')
            # 单册刮削不再读/校验卷号：旧的 volume 参数即使冲突也照常取标题 / ISBN / 简介 / 日期
            assert call('scrape/fetch-volume-link', dict(link=one, volume='2')) == dict(
                title='Independent volume 第1巻', gtin='9784048544948', date='2012-04', summary='Book summary')
            multi = 'https://www.evastore.jp/shop/g/gZ0000805, https://bgm.tv/subject/910001 https://example.com/x'
            assert call('scrape/fetch-volume-link', dict(link=multi)) == dict(
                title='Independent volume 第1巻', gtin='9784048544948', date='2012-04', summary='Book summary')
            assert 'err' in call('scrape/fetch-volume-link', dict(link=one.replace('bgm.tv', 'bgm.tv.example')))
            assert call('scrape/fetch-volume-link', dict(link='https://bangumi.tv/subject/910002', volume='02'))['title'] == 'Independent volume'
            print('PASS: explicit Bangumi volume link, partial date, no association, multi-link and host validation')
            req = dict(source='bangumi', id='186980', term=series, sources=['bangumi', 'kxx'], fillMissing=True,
                       minScore=100, kmoeName=station)
            picked = call('scrape/fetch', req)['meta']
            assert (picked['kxxId'], picked['kmoeName']) == ('6179bf', station), picked
            assert tuple(picked[k.lower()] for k in DATE) == NEW, picked
            assert queries == [station], queries
            rows = call('scrape/fetch', {'source': 'bangumi', 'id': '186980', 'volumes': True})['volumes']
            assert [(v['volume'], v['title']) for v in rows] == [('1', ''), ('2', '归途 (02)')], rows
            queries.clear()
            for name in (station + ' A', station + ' B', '无唯一命中的完整站名'):
                missed = call('scrape/fetch', dict(req, kmoeName=name))['meta']
                assert not missed['kxxId'], missed
            assert series not in queries, queries
            direct = call('scrape/fetch', dict(req, ids={'kxx': '6179bf'}, kmoeName='不同站名'))['meta']
            assert direct['kxxId'] == '6179bf' and direct['kmoeName'] == station, direct
            for sid in ('6157', '6153'):
                items = call('scrape/volumes', {'id': sid, 'name': ARTBOOK, 'series': artbooks[sid][1]})['items']
                check_artbook_volumes(items)
        finally:
            call('config', cfg)
            server.shutdown()
            thread.join()
    print('PASS: KMOE exact station matching; combined artbook titles and dates from volume 1 or 2 anchor')
    return items


def check_rename_sequence(call, folder):
    v, sp = folder / 'regular.cbz', folder / 'special.cbz'
    bundle(v, '<ComicInfo><Series>Rename test</Series><Volume>4</Volume><Number>9</Number></ComicInfo>')
    bundle(sp, '<ComicInfo><Series>Rename test</Series><Volume>0</Volume><Number>7</Number><Format>Special</Format></ComicInfo>')
    scanned, = call('scrape/scan', {'sources': [str(folder)]})['series']
    by_path = {Path(f['path']): f for f in scanned['files']}
    files = [by_path[v], by_path[sp]]
    assert [f['label'] for f in files] == ['V04', 'SP01'], files
    job = dict(dir=str(folder), series=scanned['name'], files=files)
    request = dict(dir_tpl='', file_tpl='{prefix}{seq}', jobs=[job])

    def names(tpl, selected=files):
        query = dict(request, file_tpl=tpl, jobs=[dict(job, files=selected)])
        rows = call('scrape/rename/preview', query)['rows']
        return [Path(row['dst']).name for row in rows]

    expected = ['V04.cbz', 'SP07.cbz']
    before = {p: digest(p) for p in (v, sp)}
    assert names('{prefix}{seq}') == expected
    assert names('{prefix}{SEQ:3}') == ['V004.cbz', 'SP007.cbz']
    assert names('{prefix}{id}') == ['V04.cbz', 'SP00.cbz']
    assert names('{prefix}{seq}', [dict(files[1], number='')]) == ['SP01.cbz']
    assert names('{prefix}{seq}', [dict(files[0], volume='')]) == ['V04.cbz']
    assert all(digest(p) == old for p, old in before.items())
    result = call('scrape/rename', request)
    assert result['ok'] and result['moved'] == 2 and not result['failed'], result
    for old, new in zip((v, sp), expected):
        assert not old.exists() and digest(folder / new) == before[old]
    print('PASS: rename sequence matches prefix, isolated preview and apply; old id unchanged')


def run(exe, work, live=False):
    binary = work / 'runtime'
    shutil.copytree(exe.parent, binary, ignore=shutil.ignore_patterns('config.json', 'config.path', '*.log', '*WebView2', '*-setup.exe'))
    (binary / 'config.json').write_text('{"scrape_backup":true}', encoding='utf-8')
    first_port = free_port()
    base = ''

    def call(route, body=None):
        req = urllib.request.Request(base + '/api/' + route,
                                     None if body is None else json.dumps(body).encode(),
                                     {'Content-Type': 'application/json'})
        try:
            with urllib.request.urlopen(req, timeout=30) as resp:
                return json.load(resp)
        except urllib.error.HTTPError as e:
            return json.load(e)

    def wait(route, errors=0):
        for _ in range(200):
            s = call(route)
            if not s['running']:
                assert s['phase'] == '完成' and s['err'] == errors, s
                return s
            time.sleep(.05)
        raise AssertionError('job timeout')

    def start(src, out, mode='convert', **kw):
        j = call('start', dict(sources=[str(src)], out=str(out), mode=mode, target='komga', **kw))
        assert j.get('ok'), j
        return wait('status', kw.get('expected_errors', 0))

    def write(*jobs, errors=0):
        j = call('scrape/write', dict(jobs=jobs, target='kavitacustom', extraIds=False, cover=False, skipNumber=True))
        assert j.get('ok'), j
        return wait('scrape/status', errors)

    def scan(path):
        j = call('scrape/scan', {'sources': [str(path)]})
        assert len(j.get('series', [])) == 1, j
        return j['series'][0]

    def job(folder, meta, files, **k):
        return dict(dir=str(folder), meta=meta, files=files, **k)

    def file(path, date=NEW, **k):
        return dict(path=str(path), year=date[0], month=date[1], day=date[2], **k)

    source = work / 'source'
    library = work / 'library'
    title = 'EVA測試 劇場版 Evangelion 2.0 分鏡集'
    ebook = source / title / '[Kox][EVA測試劇場版]Vol.01.epub'
    opf = ('<package xmlns:dc="http://purl.org/dc/elements/1.1/"><metadata>'
           '<dc:title>EVA測試劇場版 - Vol.01</dc:title>'
           '<dc:series>EVA測試劇場版Evangelion2.0分鏡集</dc:series>'
           '<dc:date>2023-03-12</dc:date></metadata>'
           '<manifest>' + ''.join(f'<item id="p{i}" href="p{i}.xhtml" media-type="application/xhtml+xml"/>' for i in range(1, 4))
           + '</manifest><spine>' + ''.join(f'<itemref idref="p{i}"/>' for i in range(1, 4)) + '</spine></package>')
    bundle(ebook, opf, epub=True)
    env = dict(os.environ, WEBVIEW2_USER_DATA_FOLDER=str(work / 'webview-profile'))
    proc = subprocess.Popen([str(binary / exe.name)], cwd=binary, env=env)
    try:
        for _ in range(150):
            assert proc.poll() is None, 'isolated process exited before serving'
            for port in range(first_port, 8805):
                base = f'http://127.0.0.1:{port}'
                try:
                    cfg_path = call('config').get('cfg', {}).get('config_path')
                    if cfg_path and Path(cfg_path).parent.resolve() == binary.resolve():
                        break
                except OSError:
                    pass
            else:
                time.sleep(.1)
                continue
            break
        else:
            raise AssertionError('isolated ComicManager did not start')
        folder = work / 'series-only'
        old_xml = '<ComicInfo><Series>Old</Series><Title>Book</Title><Volume>03</Volume><Number>7</Number><Format>Special</Format><GTIN>123</GTIN><VolumeUrl>https://bgm.tv/subject/3</VolumeUrl><Year>2001</Year><Month>02</Month><SeriesCompleteness>缺正卷</SeriesCompleteness><Other attr="yes">Keep</Other></ComicInfo>'
        a, b = folder / 'a.cbz', folder / 'b.cbz'
        bundle(a, old_xml)
        bundle(b)
        meta = dict(series='New', summary='Series summary', year='2020', publisher='New pub',
                    storyArc='Arc', storyArcNumber='2', manga='Yes', notes='Read me')
        drafts = [file(a, volume='19', summary='Never written'), file(b, title='Never written')]
        p = call('scrape/preview', dict(meta=meta, filePath=str(a), seriesOnly=True, skipNumber=True))
        assert 'xml' in p, p
        write(job(folder, meta, drafts, seriesOnly=True))
        actual = ET.fromstring(raw(a))
        assert ET.tostring(actual) == ET.tostring(ET.fromstring(p['xml']))
        preserved = {n.tag: ET.tostring(n) for n in ET.fromstring(old_xml) if n.tag not in ('Series', 'SeriesCompleteness')}
        assert preserved == {n.tag: ET.tostring(n).strip() for n in actual if n.tag in preserved}
        assert actual.findtext('Series') == 'New' and actual.findtext('Publisher') == 'New pub'
        assert actual.findtext('StoryArc') == 'Arc' and actual.findtext('StoryArcNumber') == '2'
        assert actual.findtext('Manga') == 'Yes' and 'Read me' in (actual.findtext('Notes') or '')
        assert actual.find('Summary') is None and ET.fromstring(raw(b)).find('Title') is None
        side = json.loads((folder / 'series.json').read_text(encoding='utf-8-sig'))
        assert side['summary'] == 'Series summary'
        assert actual.find('SeriesCompleteness') is None and side['completeness'] == '完整'
        once = digest(a)
        write(job(folder, meta, drafts, seriesOnly=True))
        assert digest(a) == once
        assert scan(folder)['existing']['completeness'] == '完整'
        marked = dict(meta, completeness='缺正卷')
        write(job(folder, marked, drafts, seriesOnly=True))
        actual = ET.fromstring(raw(a))
        assert actual.find('SeriesCompleteness') is None
        assert ET.fromstring(raw(b)).find('SeriesCompleteness') is None
        side = json.loads((folder / 'series.json').read_text(encoding='utf-8-sig'))
        assert side['completeness'] == '缺正卷'
        assert scan(folder)['existing']['completeness'] == '缺正卷'
        mixed = work / 'mixed-apply'
        ma, mb, mc = mixed / 'a.cbz', mixed / 'b.cbz', mixed / 'c.cbz'
        for pth, name in ((ma, 'A'), (mb, 'B'), (mc, 'C')):
            bundle(pth, f'<ComicInfo><Series>Old</Series><Title>{name}</Title><Volume>1</Volume><Number>1</Number></ComicInfo>')
        mmeta = dict(series='NewSeries', publisher='NewPub', summary='Mixed', year='2020')
        mfiles = [
            dict(path=str(ma), seriesOnly=True),
            file(mb, volume='2', number='2', title='Changed', format='', gtin='', web=''),
            dict(path=str(mc), seriesOnly=True),
        ]
        write(job(mixed, mmeta, mfiles, partial=True))
        ra, rb, rc = (ET.fromstring(raw(x)) for x in (ma, mb, mc))
        assert ra.findtext('Series') == 'NewSeries' and ra.findtext('Publisher') == 'NewPub' \
            and ra.findtext('Title') == 'A' and ra.findtext('Volume') == '1', ET.tostring(ra)
        assert rb.findtext('Series') == 'NewSeries' and rb.findtext('Title') == 'Changed', ET.tostring(rb)
        assert rc.findtext('Series') == 'NewSeries' and rc.findtext('Publisher') == 'NewPub' \
            and rc.findtext('Title') == 'C', ET.tostring(rc)
        mside = json.loads((mixed / 'series.json').read_text(encoding='utf-8-sig'))
        assert mside['summary'] == 'Mixed' and mside['publisher'] == 'NewPub', mside
        print('PASS: series-only preview/write, XML/JSON, completeness persistence, mixed apply and rescan')
        check_rename_sequence(call, work / 'rename-sequence')
        report = ['系列\t示例', '替换\tKMOE：简介', '单册\tBangumi：简介 2 条', '获取\tBangumi：作者',
                  '未命中\tMangaDex：相似度不足', '命中\tBangumi #6133', '补充\tMangaUpdates：阅读方向']
        assert call('log', {'lines': report + [report[1]]})['ok']
        rows = call('scrape/status')['log'][-7:]
        assert [x['l'] for x in rows] == ['group', 'match', 'miss', 'fetch', 'fill', 'replace', 'volume'], rows
        assert [x['seq'] for x in rows] == sorted({x['seq'] for x in rows}), rows
        print('PASS: ordered and deduplicated scrape report with distinct display categories')
        art_rows = station_match_check(call)
        art = work / ARTBOOK
        art.mkdir()
        (art / 'series.json').write_text('{"multiVolume":"true"}', encoding='utf-8')
        first_name = art_rows[0]['title']
        spaced_alias = first_name.replace('リオン', 'リ オン')
        for i, row in enumerate(art_rows, 1):
            # V01 reproduces the original title collision. V02 can be recovered by scraping.
            tag = f'<Title>{row["title"]}</Title>' if i != 2 else ''
            bundle(art / f'{ARTBOOK} v{i:02}.cbz', f'<ComicInfo><Series>{ARTBOOK}</Series>'
                   f'<SeriesOriginal>{spaced_alias}</SeriesOriginal><Volume>{i}</Volume>{tag}</ComicInfo>')
        scanned = scan(art)
        assert [f['localTitle'] for f in scanned['files']] == [first_name, '', art_rows[2]['title']], scanned
        # KMOE can replace the numbered alias with the unnumbered Japanese series name on write.
        unnumbered_alias = ARTBOOK_STEM.replace('リオン', 'リ オン')
        art_meta = dict(series=ARTBOOK, seriesOriginal=unnumbered_alias, multiVolume='true', bangumiId='6157', kxxId='25447')
        art_files = [file(f['path'], tuple(v['date'].split('-')), volume=v['volume'], title=v['title'], web=v['url'])
                     for f, v in zip(scanned['files'], art_rows)]
        preview = call('scrape/preview', {'meta': {**art_meta, 'volume': '1', 'title': first_name}})
        assert ET.fromstring(preview['xml']).findtext('Title') == first_name, preview
        write(job(art, art_meta, art_files, multi=True))
        art_after = scan(art)
        assert art_after['existing']['seriesOriginal'] == unnumbered_alias, art_after
        assert [f['localTitle'] for f in art_after['files']] == [v['title'] for v in art_rows], art_after
        # A generated/legacy placeholder is still not a formal single-volume title.
        placeholder = work / 'combined-placeholders'
        for i, placeholder_title in enumerate(('EVA原画集 - 第1巻', '卷 02'), 1):
            bundle(placeholder / f'v{i:02}.cbz', f'<ComicInfo><Series>{ARTBOOK}</Series><MultiVolume>true</MultiVolume>'
                   f'<Volume>{i}</Volume><Title>{placeholder_title}</Title></ComicInfo>')
        assert all(not f['localTitle'] for f in scan(placeholder)['files'])
        saved = call('scrape/original', {'dir': str(art)})
        write(job(art, saved['meta'], saved['files'], multi=True, restore=True))
        assert [ET.fromstring(raw(Path(f['path']))).findtext('Title', '') for f in art_files] == [first_name, '', art_rows[2]['title']]
        print('PASS: combined artbook first title survives scan, XML preview, CBZ write, rescan and rollback')
        if live:
            eva = call('scrape/fetch', dict(source='bangumi', id='6133', volumes=True))
            rows = eva['volumes']
            assert len(rows) == 14 and [v['volume'] for v in rows] == [str(i) for i in range(1, 15)], rows
            assert rows[0]['url'].endswith('/6106') and rows[1]['url'].endswith('/6107'), rows[:2]
            assert len({eva['meta']['summary'], rows[0]['summary'], rows[1]['summary']}) == 3 and all(v['summary'] for v in rows[:2]), eva
            folder = work / 'eva-summary'
            files = []
            for v in rows[:2]:
                p = folder / ('v' + v['volume'] + '.cbz')
                bundle(p, '<ComicInfo><Summary>Original</Summary></ComicInfo>')
                files.append(file(p, volume=v['volume'], summary=v['summary'], summaryOverride=True))
            preview = call('scrape/preview', dict(meta=dict(eva['meta'], summary=rows[0]['summary']), seriesMeta=eva['meta']))
            assert ET.fromstring(preview['xml']).findtext('Summary') == rows[0]['summary'], preview
            assert json.loads(preview['seriesJson'])['summary'] == eva['meta']['summary'], preview
            state = write(job(folder, eva['meta'], files))
            assert any(x['l'] == 'match' for x in state['log']), 'write must not clear scrape reports'
            readback = scan(folder)
            assert readback['existing']['summary'] == eva['meta']['summary'], readback['existing']
            assert [f['summary'] for f in readback['files']] == [v['summary'] for v in rows[:2]], readback
            print(f"PASS: live Bangumi 6133; {sum(bool(v['summary']) for v in rows)}/{len(rows)} summaries, distinct series and book summaries after CBZ write and rescan")
            live_art = call('scrape/volumes', {'id': '6157', 'name': ARTBOOK, 'series': first_name})
            check_artbook_volumes(live_art['items'])
            print('PASS: live EVA artbook V01–V03 titles, links and dates')
            for bid, want in (('186980', NEW), ('19375', ('2002', '12', '04'))):
                r = call('scrape/fetch', {'source': 'bangumi', 'id': bid})
                assert tuple(r.get('meta', {}).get(k.lower()) for k in DATE) == want, r
            expect = {1: ('183322', '9784048544948', '2010-06-26'),
                      2: ('183323', '9784048545907', '2011-01-26')}
            rows = None
            for bid in ('186980', '183323'):
                j = call('scrape/fetch', {'source': 'bangumi', 'id': bid, 'volumes': True})
                rows = j['volumes']
                assert {int(v['volume']): (v['url'].rsplit('/', 1)[-1], v['gtin'], v['date']) for v in rows} == expect, j
            j = call('scrape/volumes', {'source': 'bangumi', 'id': '183323'})
            assert {int(v['volume']): (v['url'].rsplit('/', 1)[-1], v['gtin'], v['date']) for v in j['items']} == expect, j
            assert all(v['title'] == '' for v in j['items']), j
            books = work / 'detective'
            files = []
            for v in j['items']:
                volume = int(v['volume'])
                p = books / f'book v{volume:02}.cbz'
                bundle(p, '<ComicInfo><Series>新世纪福音战士 碇真嗣侦探日记</Series>'
                       '<KMOEName>EVA:碇真嗣偵探日記</KMOEName>'
                       f'<Volume>{volume}</Volume><Title>EVA:碇真嗣侦探日记 - 卷{volume:02}</Title></ComicInfo>')
                files.append(file(p, tuple(v['date'].split('-')), volume=v['volume'], web=v['url'], title=v['title']))
            assert all(not f['localTitle'] and f['title'] for f in scan(books)['files'])
            unmatched = books / 'book v03.cbz'
            bundle(unmatched)
            files.append(file(unmatched, EMPTY, volume='3', dateOverride=True))
            write(job(books, dict(series='Detective', year='2010', month='06', day='26'), files))
            for v, f in zip(j['items'], files):
                root = ET.fromstring(raw(Path(f['path'])))
                check_date(root, tuple(v['date'].split('-')))
                assert root.find('Title') is None and root.findtext('Volume') == v['volume'], ET.tostring(root)
            check_date(ET.fromstring(raw(unmatched)), EMPTY)
            print('PASS: live Detective Diary V1 2010-06-26 / V2 2011-01-26, series/volume anchors and CBZ write')
        with urllib.request.urlopen(base + '/', timeout=10) as resp:
            page = resp.read().decode('utf-8')
        browser_check(page, work, art_after)
        st = start(source, library)
        assert st['ok'] == 1, st
        a, = library.rglob('*.cbz')
        original_a = ET.fromstring(raw(a))
        check_date(original_a, EMPTY)
        assert original_a.findtext('KMOEName') == title, raw(a)
        assert original_a.find('Title') is None and original_a.findtext('Volume') == '1', raw(a)
        cfg = call('config')['cfg']
        assert cfg['scrape_backup'] is True and cfg['volume_title_fallback'] is False
        assert call('config', {'cfg': {**cfg, 'volume_title_fallback': True}})['ok']
        assert call('config')['cfg']['volume_title_fallback'] is True
        titled = work / 'library-titled'
        assert start(source, titled, volume_title_fallback=True)['ok'] == 1
        with_title, = titled.rglob('*.cbz')
        titled_meta = ET.fromstring(raw(with_title))
        assert titled_meta.findtext('Title') == '卷 01' and titled_meta.findtext('Volume') == '1'
        assert scan(with_title.parent)['files'][0]['title'] == '卷 01'
        assert call('config', {'cfg': cfg})['ok']
        print('PASS: volume title defaults off, persists, and writes only Title in conversion')

        test_book = work / 'scrape-title' / 'Book v02.cbz'
        bundle(test_book, '<ComicInfo><Series>Book</Series><Volume>2</Volume></ComicInfo>')
        meta = dict(series='Book')
        named = file(test_book, EMPTY, volume='2', title='卷 02')
        preview = call('scrape/preview', {'meta': {**meta, 'volume': named['volume'], 'title': named['title']}})
        assert ET.fromstring(preview['xml']).findtext('Title') == '卷 02'
        write(job(test_book.parent, meta, [named]))
        assert ET.fromstring(raw(test_book)).findtext('Title') == '卷 02'
        assert scan(test_book.parent)['files'][0]['title'] == '卷 02'
        saved = call('scrape/original', {'dir': str(test_book.parent)})
        write(job(test_book.parent, saved['meta'], saved['files'], restore=True))
        assert ET.fromstring(raw(test_book)).find('Title') is None
        print('PASS: scraped volume title agrees in XML preview, actual CBZ, rescan and rollback')

        extras = work / 'EVA_碇真嗣育成计划'
        name = 'EVA:碇真嗣育成计划'
        expected = ['增刊+番外+序章', '外传01-10']
        for i, title in enumerate(expected, 1):
            p = extras / f'{extras.name} v{i:02d} ({title}).cbz'
            # Both metadata spelling and Windows-safe series prefix are accepted.
            prefix = name if i == 1 else extras.name
            bundle(p, f'<ComicInfo><Series>{name}</Series><Volume>{i}</Volume>'
                   f'<Title>{prefix} - {title}</Title><Format>Special</Format></ComicInfo>')
        books = scan(extras)['files']
        assert [f['localTitle'] for f in books] == expected, books
        assert [f['title'] for f in books] == [name + ' - ' + expected[0], extras.name + ' - ' + expected[1]]
        write(job(extras, dict(series=name), [{**f, 'title': f['localTitle']} for f in books]))
        assert [f['title'] for f in scan(extras)['files']] == expected
        saved = call('scrape/original', {'dir': str(extras)})
        assert {f['title'] for f in saved['files']} == {f['title'] for f in books}
        print('PASS: both EVA special subtitles, original-title baseline and actual CBZ write')
        good_bytes = digest(a)
        with a.open('rb'):
            st = start(source, library, overwrite=True, expected_errors=1)
        assert st['ok'] == 0 and digest(a) == good_bytes and not list(library.rglob('*.tmp')), st
        print('PASS: EPUB date ignored, KMOE name preserved, failed overwrite preserves old CBZ')

        folder = a.parent
        b, c, d = (folder / n for n in ('zbook v02 (Extras).cbz', 'zbook v03.cbz', 'zbook v04.cbz'))
        series = original_a.findtext('Series')
        originals = [('1998', '07', '09'), ('2001', '', '')]
        for i, (p, date) in enumerate(zip((b, c), originals), 2):
            xml = (f'<ComicInfo><Series>{series}</Series><Volume>{i}</Volume>'
                   + ''.join(f'<{k}>{v}</{k}>' for k, v in zip(DATE, date) if v)
                   + ('<Title>Cat | Dog</Title><Summary>Original | summary</Summary>' if p == b else '')
                   + '</ComicInfo>')
            bundle(p, xml)
        init = dict(series=series, year=NEW[0], month=NEW[1], day=NEW[2], bangumiId='186980',
                    summary='scraped summary', locked='true', multiVolume='true')
        side = folder / 'series.json'
        st = write(job(folder, init, [file(a, volume='1'), file(b, ('2011', '07', '18'), volume='2'), file(c, volume='3')]))
        assert not st['err']
        for p, date in ((a, NEW), (b, ('2011', '07', '18')), (c, NEW)):
            check_date(ET.fromstring(raw(p)), date)
        assert json.loads(side.read_text(encoding='utf-8'))['releaseYear'] == int(NEW[0])
        o = call('scrape/original', {'dir': str(folder)})
        restored = {Path(f['path']): f for f in o['files']}
        assert set(restored) == {a, b, c}, o
        assert o['meta']['year'] == ''
        for p, want in zip((a, b, c), (EMPTY, *originals)):
            assert tuple(restored[p][k.lower()] for k in DATE) == want
        assert restored[b]['title'] == 'Cat | Dog'
        assert restored[b]['summary'] == 'Original | summary'
        print('PASS: scraped dates written, per-book originals returned (none/full/partial)')

        preview = call('scrape/preview', dict(meta={**init, **{k.lower(): '' for k in DATE}}, restore=True))
        check_date(ET.fromstring(preview['xml']), EMPTY)
        original_meta = {**o['meta'], 'locked': 'true', 'multiVolume': 'true'}
        side_before = digest(side)
        write(job(folder, original_meta, [restored[a]], restore=True, seriesAssets=False))
        check_date(ET.fromstring(raw(a)), EMPTY)
        assert digest(side) == side_before
        check_date(ET.fromstring(raw(c)), NEW)
        a_scan = next(f for f in scan(folder)['files'] if Path(f['path']) == a)
        assert all(not a_scan[k.lower()] for k in DATE), a_scan
        write(job(folder, original_meta, [restored[b], restored[c]], restore=True))
        for p, want in zip((a, b, c), (EMPTY, *originals)):
            root = ET.fromstring(raw(p))
            check_date(root, want)
            assert root.find('BangumiId') is None and root.find('ScrapedAt') is None
        rb = ET.fromstring(raw(b))
        assert rb.findtext('Title') == 'Cat | Dog' and rb.findtext('Summary') == 'Original | summary'
        assert rb.find('Number') is None and rb.find('Format') is None
        rc = ET.fromstring(raw(c))
        assert rc.find('Summary') is None
        s = scan(folder)
        b_scan = next(f for f in s['files'] if Path(f['path']) == b)
        assert b_scan['number'] == '' and b_scan['format'] == '' and b_scan['year'] == '1998', b_scan
        assert not s['scraped'] and s['locked'] and s['existing']['multiVolume'] == 'true'
        side_restored = json.loads(side.read_text(encoding='utf-8'))
        assert not {'summary', 'releaseYear', 'externalIds'}.intersection(side_restored), side_restored
        print('PASS: preview/one-book/rescan/final restore, exact dates and cleared summary/IDs/stamp')

        bundle(d, '<ComicInfo><Series>Untouched</Series><Year>1977</Year></ComicInfo>')
        untouched = digest(d)
        assert len(call('scrape/original', {'dir': str(folder)})['files']) == 3
        side_before = digest(side)
        write(job(folder, original_meta, [restored[a], restored[b]], restore=True, seriesAssets=False))
        assert digest(side) == side_before and digest(d) == untouched
        write(job(folder, init, [file(a, volume='1'), file(folder / 'nonexistent.cbz')]), errors=1)
        assert digest(side) == side_before and digest(d) == untouched
        side.unlink()
        side.mkdir()
        write(job(folder, init, [file(a, volume='1')]), errors=1)
        side.rmdir()
        assert not list(folder.glob('*.tmp'))
        print('PASS: no-archive book untouched; archive and sidecar failures reported')

        repacked = work / 'repacked'
        st = start(folder, repacked, mode='repack')
        assert st['ok'] == 4, st
        rb, = repacked.rglob('*#002.cbz')
        before, after = raw(b), raw(rb)
        assert ET.fromstring(after).findtext('Number') == '2'
        for key in DATE:
            assert ET.fromstring(before).findtext(key) == ET.fromstring(after).findtext(key)
        assert before.split('<!-- ===== 写入前留档')[1].split('-->')[0].splitlines() == after.split('<!-- ===== 写入前留档')[1].split('-->')[0].splitlines()
        old = digest(rb)
        st = start(folder, repacked, mode='repack', overwrite=False)
        assert st['skip'] == 4 and digest(rb) == old, st
        print('PASS: repack preserves archive comment and does not overwrite without permission')

        write(job(folder, init, [file(a, volume='1')]))
        check_date(ET.fromstring(raw(a)), NEW)
        print('PASS: repeat scrape restores Bangumi date after rollback')

        def pxml(meta, target='kavita', **kw):
            p = call('scrape/preview', dict(meta=meta, target=target, pageCount=3, **kw))
            assert 'xml' in p, p
            return p['xml']
        xml = pxml(dict(series='Fmt', volume='3', number='7', format='Special'))
        assert '<Volume>0</Volume>' in xml and '<Number>7</Number>' in xml, xml
        xml = pxml(dict(series='Fmt', volume='2', number='9', format='One-Shot'), skipNumber=True)
        assert '<Volume>' not in xml and '<Number>' not in xml and '<Format>One-Shot</Format>' in xml, xml
        xml = pxml(dict(series='Book (9)', volume='', number='', format='TPB'), skipNumber=True)
        assert '<Series>Book (9)</Series>' in xml and '<Volume>' not in xml and '<Number>' not in xml, xml
        xml = pxml(dict(series='Fmt', volume='3', number='7', format=''), skipNumber=True)
        assert '<Volume>3</Volume>' in xml and '<Number>' not in xml, xml
        xml = pxml(dict(series='Fmt', volume='3', number='7', format='Annual'), skipNumber=True)
        assert '<Volume>3</Volume>' in xml and '<Number>7</Number>' in xml, xml
        xml = pxml(dict(series='Fmt', volume='3', number='7', format='Special'), target='komga')
        assert '<Number>6.5</Number>' in xml and '<Volume>3</Volume>' in xml, xml
        print('PASS: number rules for normal / SP / One-Shot / TPB and target presets')
    finally:
        if proc.poll() is None:
            proc.terminate()
            proc.wait(timeout=10)
    print('PASS: all regression checks completed', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--exe', type=Path, default=ROOT / 'src/app/bin/Release/net48/ComicManager.exe')
    parser.add_argument('--temp-root', type=Path, default=Path(os.environ.get('CC_TEMP_ROOT', 'E:/temp')))
    parser.add_argument('--live', action='store_true', help='also fetch two real Bangumi subjects')
    args = parser.parse_args()
    work = Path(tempfile.mkdtemp(prefix='comicmanager-restore-', dir=args.temp_root))
    print(f'Isolated test: {work}', flush=True)
    run(args.exe.resolve(), work, args.live)
