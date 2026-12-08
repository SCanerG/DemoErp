// PDF'ten sipariş hazırlama ekranı: önizleme, kullanıcı onayı ve formu doldurma.
import { type ReactNode, useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { api, errorText } from '../api';
import { t } from '../i18n';
import { OrderReview, createHarness, fillOrder, readOrderNumber, verifyOrder } from './browserOrderProvider';
import type { DesktopHarness } from './desktopAgent';
import { buildTeaching, loadTeachings, step, type Step, type StepControl, storeTeaching, validateTeaching } from './teaching';
import { useVoice, VoiceControls } from './VoiceControls';

type Preview = {
  ticket: string; pricesDiffer: boolean; modelCalls: number; totalTokens?: number; ocrMilliseconds: number; totalMilliseconds: number;
  document: { reference: string; customer: string; currency: string; lines: { product: string; quantity: number; unitPrice?: number }[] };
  draft: { customerId: string; warehouseId: string; warehouse: string; total: number; currency: string;
    lines: { productId: string; product: string; quantity: number; unitPrice: number; lineTotal: number }[] };
};
type Phase = 'idle' | 'extracting' | 'filling' | 'review' | 'saving' | 'saved' | 'uncertain';
const orderValues = (preview: Preview) => ({
  customerId: preview.draft.customerId, warehouseId: preview.draft.warehouseId, total: preview.draft.total,
  lines: preview.draft.lines.map(line => ({ productId: line.productId, quantity: line.quantity, price: line.unitPrice, total: line.lineTotal })),
});
export function LocalDesktopWorkspace({ children, userId, canWrite }: { children: ReactNode; userId: string; canWrite: boolean }) {
  const { pathname } = useLocation();
  const navigate = useNavigate();
  const [message, setMessage] = useState('');
  const voice = useVoice(setMessage);
  const [phase, setPhase] = useState<Phase>('idle');
  const [file, setFile] = useState<File>();
  const [preview, setPreview] = useState<Preview>();
  const [approved, setApproved] = useState(false);
  const [error, setError] = useState('');
  const [order, setOrder] = useState('');
  const [actions, setActions] = useState(0);
  const [name, setName] = useState('');
  const [recording, setRecording] = useState(false);
  const [lesson, setLesson] = useState<Step[]>([]);
  const key = 'demoerp.teaching.v2.' + userId;
  const [saved, setSaved] = useState(() => loadTeachings(localStorage, key));
  const [selected, setSelected] = useState('');
  const [metrics, setMetrics] = useState<{ prepare: number; save?: number }>();
  const harness = useRef<DesktopHarness>(undefined);
  const stopRef = useRef<() => void>(() => { });
  const [testLesson, setTestLesson] = useState(false);
  const [tested, setTested] = useState(false);
  const running = useRef<AbortController>(undefined);
  const current = useRef<Phase>('idle');
  const arm = useRef<string>(undefined);
  const navigation = useRef<HTMLAnchorElement>(null);

  useEffect(() => () => running.current?.abort(), []);
  useEffect(() => {
    // Emergency stop: Escape cancels the agent, the microphone and playback from any screen.
    const emergency = (event: KeyboardEvent) => { if (event.key === 'Escape' && event.isTrusted) stopRef.current(); };
    window.addEventListener('keydown', emergency, true);
    return () => window.removeEventListener('keydown', emergency, true);
  }, []);
  useEffect(() => {
    if (!recording) return;
    function record(event: Event) {
      if (!event.isTrusted || location.pathname !== '/orders/new' || !(event.target instanceof Element)) return;
      const target = event.target.closest('form[data-local-order] [data-local-control]');
      const value = target?.getAttribute('data-local-control');
      if (event.type === 'click' && value === 'save') {
        event.preventDefault();
        event.stopPropagation();
        return;
      }
      const control: StepControl | undefined = event.type === 'click' && value === 'add' ? 'add' :
        event.type === 'change' && (value === 'customer' || value === 'product' || value === 'quantity') ? value : undefined;
      if (control) setLesson(previous => previous.length >= 31 ? previous : [...previous, step(control)]);
    }
    document.addEventListener('click', record, true);
    document.addEventListener('change', record, true);
    return () => {
      document.removeEventListener('click', record, true);
      document.removeEventListener('change', record, true);
    };
  }, [recording]);

  function move(value: Phase) {
    current.current = value;
    setPhase(value);
  }

  function stop() {
    running.current?.abort();
    running.current = undefined;
    harness.current?.stopExecution();
    harness.current = undefined;
    arm.current = undefined;
    setApproved(false);
    setRecording(false);
    voice.stop();
    if (current.current === 'saving') {
      move('uncertain');
      setError(t('localOrderUncertain'));
      return;
    }
    if (current.current !== 'uncertain') {
      setPreview(undefined);
      move('idle');
      if (pathname === '/orders/new') navigate('/agent-center');
    }
  }

  stopRef.current = () => { if (current.current !== 'idle' || recording || voice.phase !== 'idle') stop(); };

  function claimTicket() {
    if (recording) throw new Error('localOrderApproval');
    if (current.current === 'idle' || current.current === 'saved') return;
    const ticket = arm.current;
    arm.current = undefined;
    if (current.current !== 'saving' || !ticket) throw new Error('localOrderApproval');
    return ticket;
  }

  async function prepare() {
    if (!file || running.current || current.current !== 'idle' || recording) return;
    const task = new AbortController();
    running.current = task;
    setError('');
    setOrder('');
    setTested(false);
    move('extracting');
    try {
      const started = performance.now();
      const form = new FormData();
      form.append('file', file);
      form.append('message', message);
      const draft = await api<Preview>('/ai/local/order-preview', { method: 'POST', body: form, signal: task.signal });
      task.signal.throwIfAborted();
      if (pathname === '/orders/new') throw new Error('localOpenFromAgent');
      move('filling');
      navigation.current?.click();
      const workflow = testLesson ? buildTeaching(name, lesson, saved) : saved.find(item => item.name === selected);
      harness.current = createHarness(task.signal);
      setActions(await fillOrder(harness.current, orderValues(draft), workflow));
      task.signal.throwIfAborted();
      if (!testLesson) harness.current.requestUserApproval();
      setMetrics({ prepare: Math.round(performance.now() - started) });
      setPreview(draft);
      setTested(testLesson);
      move('review');
      const items = draft.draft.lines.map(line => line.product + ' ' + line.quantity).join(', ');
      void voice.speak(draft.document.customer + '. ' + items + '. ' + 'Sipariş toplamı ' + draft.draft.total + ' ' + draft.draft.currency + '. ' +
        (draft.pricesDiffer ? 'Belgedeki fiyatla ERP fiyatı farklı. ' : '') + 'Kaydetmeden önce inceleme gerekiyor.');
    } catch (err) {
      if (!task.signal.aborted) { setError(errorText(err)); move('idle'); }
    } finally {
      if (running.current === task) running.current = undefined;
    }
  }

  async function save(event: React.MouseEvent<HTMLButtonElement>) {
    if (!event.nativeEvent.isTrusted || !preview || current.current !== 'review' || !approved || running.current || testLesson) return;
    const task = new AbortController();
    running.current = task;
    let clickedSave = false;
    try {
      const agent = harness.current;
      if (!agent) throw new Error('localOrderApproval');
      const started = performance.now();
      // The review may have taken minutes: a fresh harness gets a fresh time budget and re-reads the screen.
      const writer = createHarness(task.signal);
      harness.current = writer;
      verifyOrder(writer, orderValues(preview));
      writer.requestUserApproval();
      writer.grantApproval(event.nativeEvent);
      arm.current = preview.ticket;
      move('saving');
      clickedSave = true;
      writer.clickElement({ control: 'save' });
      if (arm.current !== undefined) {
        // React Hook Form resolves validation asynchronously before it invokes the existing handler.
        await new Promise(resolve => window.setTimeout(resolve, 100));
      }
      const number = await readOrderNumber(writer, task.signal);
      setMetrics(previous => previous && { ...previous, save: Math.round(performance.now() - started) });
      setOrder(number);
      setFile(undefined);
      setPreview(undefined);
      move('saved');
      void voice.speak('Sipariş numarası ' + number);
    } catch (err) {
      if (!task.signal.aborted) {
        const known = err instanceof Error && ['localOrderDuplicate', 'localOrderPriceChanged'].includes(err.message);
        setError(clickedSave && !known ? t('localOrderUncertain') : errorText(err));
        if (clickedSave) move('uncertain');
      }
    } finally {
      arm.current = undefined;
      if (running.current === task) running.current = undefined;
    }
  }

  function saveTeaching() {
    try {
      const list = storeTeaching(saved, buildTeaching(name, lesson, saved));
      localStorage.setItem(key, JSON.stringify(list));
      setSaved(list);
      setSelected(list[0].name);
      setTestLesson(false);
      setTested(false);
      stop();
    } catch (err) { setError(errorText(err)); }
  }

  const nonIdle = phase !== 'idle';
  const onAgent = pathname === '/agent-center';
  const onOrder = pathname === '/orders/new' || /^\/orders\/[0-9a-f-]{36}$/i.test(pathname);
  const activePanel = canWrite && voice.status?.computerUse && (onAgent || (onOrder && (nonIdle || recording || lesson.length > 0)));
  return <OrderReview.Provider value={claimTicket}>
    {activePanel && <section className="panel mb-6 space-y-4" aria-label={t('Local Desktop Agent')}>
      <h2 className="font-semibold">{t('Local Desktop Agent')}</h2>
      <Link className="sr-only" ref={navigation} to="/orders/new" tabIndex={-1}>{t('New order')}</Link>
      {onAgent && !nonIdle && <div className="space-y-3">
        <label className="field">{t('Purchase order PDF')}<input type="file" accept="application/pdf,.pdf" onChange={e => setFile(e.target.files?.[0])} /></label>
        <label className="field">{t('Your business question')}<textarea maxLength={2000} value={message} onChange={e => setMessage(e.target.value)} /></label>
        <button type="button" className="button" disabled={!file || !message.trim() || voice.phase !== 'idle' || recording}
          onClick={() => void prepare()}>{t(testLesson ? 'Test taught workflow' : 'Prepare in order form')}</button>
        {!!saved.length && <div className="flex flex-wrap items-end gap-3"><label className="field">{t('Use taught workflow')}
          <select value={selected} onChange={e => setSelected(e.target.value)}><option value="">{t('Standard steps')}</option>
            {saved.map(item => <option key={item.name} value={item.name}>{item.name} · v{item.version}</option>)}</select></label>
          {selected && <button type="button" className="button-secondary" onClick={() => {
            const item = saved.find(value => value.name === selected);
            if (item) { setLesson(item.steps); setName(item.name); setTestLesson(false); }
          }}>{t('Review and edit')}</button>}
          {selected && <button type="button" className="text-link" onClick={() => {
            const list = saved.filter(value => value.name !== selected);
            localStorage.setItem(key, JSON.stringify(list)); setSaved(list); setSelected('');
          }}>{t('Remove')}</button>}
        </div>}
        {!!saved.length && !!lesson.length && !recording && <p className="text-sm">{t('Edited steps are saved as a new version after a successful test.')}</p>}
      </div>}
      <VoiceControls voice={voice} disabled={nonIdle || recording} />
      {voice.status?.teaching && !nonIdle && <div className="space-y-3">
        <h3 className="font-medium">{t('Teaching Mode')}</h3>
        {onAgent && !recording && <button type="button" className="button-secondary" onClick={() => {
          setLesson([]); setTestLesson(false); setTested(false); setRecording(true); navigation.current?.click();
        }}>{t('Record order form actions')}</button>}
        {recording && <button type="button" className="button-secondary" onClick={() => setRecording(false)}>{t('Stop recording')}</button>}
        {!!lesson.length && !recording && <>
          <label className="field">{t('Workflow name')}<input maxLength={80} value={name} onChange={e => setName(e.target.value)} /></label>
          <ol className="list-decimal space-y-1 pl-6">{lesson.map((item, index) => <li key={index}>{t({ customer: 'Select customer step', product: 'Select product step', quantity: 'Enter quantity step', add: 'Add item' }[item.control])}
            <code className="ml-2 text-xs">{item.selector}{item.parameter ? ' ← {' + item.parameter + '}' : ''}</code>
            <label className="ml-3 text-xs">{t('Wait before step (ms)')} <input type="number" min={0} max={5000} step={100} className="input w-24" value={item.waitMs}
              onChange={e => { const waitMs = Math.max(0, Math.min(5000, Math.round(Number(e.target.value) || 0))); setTested(false); setLesson(previous => previous.map((value, i) => i === index ? { ...value, waitMs } : value)); }} /></label>
            <button type="button" className="ml-3 text-link" disabled={!index} onClick={() => setLesson(previous => { const next = [...previous]; [next[index - 1], next[index]] = [next[index], next[index - 1]]; return next; })}>{t('Move up')}</button>
            <button type="button" className="ml-3 text-link" onClick={() => setLesson(previous => previous.filter((_, i) => i !== index))}>{t('Remove')}</button></li>)}</ol>
          <p className="text-xs">{t('Precondition: empty order form. Each step is verified; any mismatch stops and asks you.')}</p>
          <button type="button" className="button-secondary" onClick={() => {
            try { buildTeaching(name, lesson, saved); validateTeaching(lesson); setTestLesson(true); setError(''); }
            catch { setError(t('localTeachingSequence')); }
          }}>{t('Use this recording for a test')}</button>
          {onOrder && <Link className="ml-3 text-link" to="/agent-center">{t('Agent Control Center')}</Link>}
        </>}
      </div>}
      {phase === 'extracting' && <p role="status">{t('Reading order PDF locally')}</p>}
      {phase === 'filling' && <p role="status">{t('Filling the ERP order form')}</p>}
      {phase === 'review' && preview && <div className="space-y-3">
        <p>{preview.document.reference} · {preview.document.customer} · {preview.draft.warehouse}</p>
        <div className="overflow-auto"><table><thead><tr>{['Product name', 'Quantity', 'PDF unit price', 'ERP unit price', 'Line total'].map(label => <th key={label}>{t(label)}</th>)}</tr></thead>
          <tbody>{preview.draft.lines.map((line, i) => <tr key={line.productId}><td>{line.product}</td><td>{line.quantity}</td>
            <td>{preview.document.lines[i].unitPrice == null ? '—' : preview.document.lines[i].unitPrice + ' ' + preview.document.currency}</td>
            <td>{line.unitPrice} {preview.draft.currency}</td><td>{line.lineTotal} {preview.draft.currency}</td></tr>)}</tbody></table></div>
        <p>{t('Order total')} · {preview.draft.total} {preview.draft.currency}</p>
        {preview.pricesDiffer && <p role="status" className="notice">{t('Document and ERP prices differ.')}</p>}
        <p className="text-sm">{t('UI actions')} {actions} · {t('OCR time')} {preview.ocrMilliseconds} ms · {t('Model calls')} {preview.modelCalls} · {t('Tokens')} {preview.totalTokens ?? '—'}
          {metrics && <> · {t('Extraction time')} {preview.totalMilliseconds} ms · {t('Total preparation')} {metrics.prepare} ms</>}</p>
        {tested && <button type="button" className="button" onClick={saveTeaching}>{t('Save tested workflow')}</button>}
        {!testLesson && <>
          <label className="flex items-center gap-2"><input type="checkbox" checked={approved} onChange={e => setApproved(e.target.checked)} />{t('I reviewed the ERP order')}</label>
          <button type="button" className="button" disabled={!approved} onClick={event => void save(event)}>{t('Approve and save in ERP')}</button>
        </>}
      </div>}
      {phase === 'saving' && <p role="status">{t('Verifying the ERP order number')}</p>}
      {phase === 'saved' && <p role="status">{t('Order number')} · {order}</p>}
      {phase === 'saved' && metrics?.save !== undefined && <p className="text-sm">{t('Save verification time')} {metrics.save} ms</p>}
      {phase === 'saved' && <button type="button" className="button-secondary" onClick={() => { stop(); navigate('/agent-center'); }}>{t('Start another document')}</button>}
      {phase === 'uncertain' && <div className="flex gap-3">
        <Link to="/orders" className="text-link">{t('Check existing orders')}</Link>
        <button type="button" className="button-secondary" onClick={() => {
          setFile(undefined); setPreview(undefined); setError(''); move('idle'); navigate('/agent-center');
        }}>{t('Start another document')}</button>
      </div>}
      {nonIdle && phase !== 'saved' && phase !== 'uncertain' && <button type="button" className="button-secondary" onClick={stop}>{t('Stop Desktop Agent')}</button>}
      {error && <p role="alert" className="error-box">{error}</p>}
    </section>}
    {children}
  </OrderReview.Provider>;
}
