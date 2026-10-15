export default function App() {
  return (
    <main className="flex min-h-screen items-center justify-center bg-slate-950 px-6 py-16 text-slate-100">
      <section aria-labelledby="welcome-title" className="w-full max-w-2xl rounded-3xl border border-slate-800 bg-slate-900 p-8 shadow-xl sm:p-12">
        <p className="mb-6 text-sm font-medium tracking-widest text-teal-300 uppercase">
          Khởi đầu dự án
        </p>
        <h1 id="welcome-title" className="text-4xl font-semibold tracking-tight sm:text-5xl">
          MiniChat Hub
        </h1>
        <p className="mt-6 text-lg leading-8 text-slate-300">
          Một không gian trò chuyện dành cho nhóm của bạn.
        </p>
        <p className="mt-4 leading-7 text-slate-400">
          Dự án đang trong giai đoạn khởi tạo. Chức năng đăng nhập và phòng chat sẽ
          được bổ sung ở các bước tiếp theo.
        </p>
      </section>
    </main>
  )
}
