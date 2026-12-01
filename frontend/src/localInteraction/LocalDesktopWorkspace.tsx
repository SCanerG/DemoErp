import { type ReactNode, useEffect, useRef, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { api, errorText } from '../api';
import { t } from '../i18n';
import { OrderReview, browserOrderProvider, type Step, teachingSchema, validateTeaching } from './browserOrderProvider';
import { useVoice, VoiceControls } from './VoiceControls';

type Preview = {
  ticket: string; pricesDiffer: boolean; modelCalls: number; totalTokens?: number; ocrMilliseconds: number; totalMilliseconds: number;
  document: { reference: string; customer: string; currency: string; lines: { product: string; quantity: number; unitPrice?: number }[] };
  draft: { customerId: string; warehouseId: string; warehouse: string; total: number; currency: string;
    lines: { productId: string; product: string; quantity: number; unitPrice: number; lineTotal: number }[] };
};
type Phase = 'idle' | 'extracting' | 'filling' | 'review' | 'saving' | 'saved' | 'uncertain';
const provider = browserOrderProvider;
const orderValues = (preview: Preview) => ({
  customerId: preview.draft.customerId, warehouseId: preview.draft.warehouseId, total: preview.draft.total,
  lines: preview.draft.lines.map(line => ({ productId: line.productId, quantity: line.quantity, price: line.unitPrice, total: line.lineTotal })),
});
function loadTeaching(key: string) {
  try { return teachingSchema.parse(JSON.parse(localStorage.getItem(key) ?? 'null')); }
  catch { return undefined; }
}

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
  const key = 'demoerp.teaching.v1.' + userId;
  const [saved, setSaved] = useState(() => loadTeaching(key));
  const [useLesson, setUseLesson] = useState(false);
  const [testLesson, setTestLesson] = useState(false);
  const [tested, setTested] = useState(false);
  const running = useRef<AbortController>(undefined);
  const current = useRef<Phase>('idle');
  const arm = useRef<string>(undefined);
  const navigation = useRef<HTMLAnchorElement>(null);

  useEffect(() => () => running.current?.abort(), []);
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
      const step: Step | undefined = event.type === 'click' && value === 'add' ? 'add' :
        event.type === 'change' && (value === 'customer' || value === 'product' || value === 'quantity') ? value : undefined;
      if (step) setLesson(previous => previous.length >= 31 ? previous : [...previous, step]);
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
    if (!/(pdf|belge|document)/iu.test(message) || !/(sipariş|siparis|order)/iu.test(message)) {
      setError(t('localOrderPrompt'));
      return;
    }
    const task = new AbortController();
    running.current = task;
    setError('');
    setOrder('');
    setTested(false);
    move('extracting');
    try {
      const form = new FormData();
      form.append('file', file);
      const draft = await api<Preview>('/ai/local/order-preview', { method: 'POST', body: form, signal: task.signal });
      task.signal.throwIfAborted();
      if (pathname === '/orders/new') throw new Error('localOpenFromAgent');
      move('filling');
      navigation.current?.click();
      const workflow = testLesson ? teachingSchema.parse({ name, version: 1, steps: lesson }) : useLesson ? saved : undefined;
      setActions(await provider.fill(orderValues(draft), task.signal, workflow));
      task.signal.throwIfAborted();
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
      provider.verify(orderValues(preview));
      arm.current = preview.ticket;
      move('saving');
      clickedSave = true;
      provider.save();
      if (arm.current !== undefined) {
        // React Hook Form resolves validation asynchronously before it invokes the existing handler.
        await new Promise(resolve => window.setTimeout(resolve, 100));
      }
      const number = await provider.orderNumber(task.signal);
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
      const workflow = teachingSchema.parse({ name, version: 1, steps: lesson });
      validateTeaching(workflow.steps);
      localStorage.setItem(key, JSON.stringify(workflow));
      setSaved(workflow);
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
        {saved && <label className="flex items-center gap-2"><input type="checkbox" checked={useLesson} onChange={e => setUseLesson(e.target.checked)} />{t('Use taught workflow')} · {saved.name}</label>}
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
          <ol className="list-decimal pl-6">{lesson.map((step, index) => <li key={index}>{t({ customer: 'Select customer step', product: 'Select product step', quantity: 'Enter quantity step', add: 'Add item' }[step])}
            <button type="button" className="ml-3 text-link" onClick={() => setLesson(previous => previous.filter((_, i) => i !== index))}>{t('Remove')}</button></li>)}</ol>
          <button type="button" className="button-secondary" onClick={() => {
            try { teachingSchema.parse({ version: 1, name, steps: lesson }); validateTeaching(lesson); setTestLesson(true); setError(''); }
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
        <p className="text-sm">{t('UI actions')} {actions} · {t('OCR time')} {preview.ocrMilliseconds} ms · {t('Model calls')} {preview.modelCalls} · {t('Tokens')} {preview.totalTokens ?? '—'}</p>
        {tested && <button type="button" className="button" onClick={saveTeaching}>{t('Save tested workflow')}</button>}
        {!testLesson && <>
          <label className="flex items-center gap-2"><input type="checkbox" checked={approved} onChange={e => setApproved(e.target.checked)} />{t('I reviewed the ERP order')}</label>
          <button type="button" className="button" disabled={!approved} onClick={event => void save(event)}>{t('Approve and save in ERP')}</button>
        </>}
      </div>}
      {phase === 'saving' && <p role="status">{t('Verifying the ERP order number')}</p>}
      {phase === 'saved' && <p role="status">{t('Order number')} · {order}</p>}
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
