// Telefon için sesli asistan: menüsüz, tam ekran, büyük mikrofon tuşu ve sesli cevap.
// Ana ekrana eklenince uygulama gibi açılır (manifest.webmanifest start_url bu sayfadır).
import { useEffect } from 'react';
import { Navigate } from 'react-router-dom';
import { useAuth } from '../Auth';
import { AccessDenied, allowed } from '../permissions';
import { getLanguage, setLanguage, t } from '../i18n';
import { LocalVoiceChat } from '../localInteraction/LocalVoiceChat';

export default function VoiceAssistant() {
  const { session } = useAuth();
  // Sesli asistan Türkçe konuşur; ekran da Türkçe açılır.
  useEffect(() => { if (getLanguage() !== 'tr') setLanguage('tr'); }, []);
  useEffect(() => { document.title = 'DemoErp · ' + t('Voice assistant'); }, []);
  if (!session) return <Navigate to="/auth/login?next=/voice" replace />;
  if (!allowed(session.user, 'write')) return <main className="p-4"><AccessDenied /></main>;
  return <main id="main-content"><LocalVoiceChat key={session.user.id} phone /></main>;
}
