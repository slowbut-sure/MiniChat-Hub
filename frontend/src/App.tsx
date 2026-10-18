import { Navigate, Route, Routes } from 'react-router'
import { useSession } from './lib/session'
import AuthPage from './pages/AuthPage'
import ChatLayout, { Welcome } from './pages/ChatLayout'
import { CreateRoom, ExploreRooms } from './pages/RoomBrowser'
import RoomPage from './pages/RoomPage'

function ProtectedChat() {
  const { session } = useSession()
  return session ? <ChatLayout key={session.user.id + session.expiresAtUtc} /> : <Navigate to="/login" replace />
}
export default function App() {
  return <Routes>
    <Route path="/login" element={<AuthPage key="login" />} />
    <Route path="/register" element={<AuthPage key="register" register />} />
    <Route path="/chat" element={<ProtectedChat />}>
      <Route index element={<Welcome />} />
      <Route path="explore" element={<ExploreRooms />} />
      <Route path="new" element={<CreateRoom />} />
      <Route path="rooms/:roomId" element={<RoomPage />} />
    </Route>
    <Route path="*" element={<Navigate to="/chat" replace />} />
  </Routes>
}
