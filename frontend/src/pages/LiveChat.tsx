import { t } from '../i18n';
import { LiveConversation } from '../localInteraction/LiveConversation';

export default function LiveChat() {
  return <section className="space-y-6">
    <div className="flex flex-wrap items-start justify-between gap-4"><div><p className="eyebrow">{t('BUSINESS INSIGHTS')}</p>
      <h1 className="text-3xl font-semibold tracking-tight">{t('Live chat')}</h1>
      <p className="mt-3 max-w-2xl text-sm leading-6 text-slate-500">{t('Ask about sales, orders and stock by voice, as if you were talking to a colleague.')}</p></div>
      <span className="ai-badge">{t('Read only')}</span></div>
    <LiveConversation />
  </section>;
}
