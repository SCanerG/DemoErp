// Canlı sohbet sayfası: yerel ve Gemini sekmeleri.
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { t } from '../i18n';
import { LiveConversation } from '../localInteraction/LiveConversation';
import { LocalVoiceChat } from '../localInteraction/LocalVoiceChat';

type Mode = 'gemini' | 'local';

export default function LiveChat() {
  const [mode, setMode] = useState<Mode>(() => sessionStorage.getItem('demoerp.live-chat.mode') === 'local' ? 'local' : 'gemini');
  const choose = (value: Mode) => { sessionStorage.setItem('demoerp.live-chat.mode', value); setMode(value); };
  return <section className="space-y-6">
    <div className="flex flex-wrap items-start justify-between gap-4"><div><p className="eyebrow">{t('BUSINESS INSIGHTS')}</p>
      <h1 className="text-3xl font-semibold tracking-tight">{t('Live chat')}</h1>
      <p className="mt-3 max-w-2xl text-sm leading-6 text-slate-500">{t('Ask about sales, orders and stock by voice, as if you were talking to a colleague.')}</p></div>
      <div className="flex items-center gap-2"><Link className="button-secondary" to="/voice">{t('Phone view')}</Link><span className="ai-badge">{t('Read only')}</span></div></div>
    <div role="tablist" aria-label={t('Live chat mode')} className="flex flex-wrap gap-2">
      {([['gemini', 'Gemini · spoken answers', 'Cloud'], ['local', 'Local · written answers', 'On this server']] as const).map(([value, label, note]) =>
        <button key={value} type="button" role="tab" aria-selected={mode === value} onClick={() => choose(value)}
          className={`rounded-lg border px-4 py-2 text-left text-sm ${mode === value ? 'border-emerald-700 bg-emerald-50 font-semibold text-emerald-900' : 'border-slate-200 hover:bg-slate-50'}`}>
          {t(label)}<span className="block text-xs font-normal text-slate-500">{t(note)}</span></button>)}
    </div>
    {mode === 'gemini' ? <LiveConversation /> : <LocalVoiceChat />}
  </section>;
}
