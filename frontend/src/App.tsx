import { BrowserRouter, Navigate, Route, Routes } from 'react-router-dom';
import { AppLayout } from './components/AppLayout';
import { ProtectedRoute } from './components/ProtectedRoute';
import { AuthProvider } from './context/AuthContext';
import { AuditLogsPage } from './features/admin/AuditLogsPage';
import { CompanySettingsPage } from './features/admin/CompanySettingsPage';
import { UsersPage } from './features/admin/UsersPage';
import { LoginPage } from './features/auth/LoginPage';
import { InvoiceDetailPage } from './features/invoices/InvoiceDetailPage';
import { InvoiceListPage } from './features/invoices/InvoiceListPage';
import { ReconciliationPage } from './features/reconciliation/ReconciliationPage';
import { DashboardReportPage } from './features/reports/DashboardReportPage';
import { UploadDropzonePage } from './features/upload/UploadDropzonePage';

export function App() {
  return (
    <BrowserRouter>
      <AuthProvider>
        <Routes>
          <Route path="/login" element={<LoginPage />} />

          <Route
            element={
              <ProtectedRoute>
                <AppLayout />
              </ProtectedRoute>
            }
          >
            <Route path="/" element={<Navigate to="/reports" replace />} />
            <Route path="/reports" element={<DashboardReportPage />} />
            <Route path="/invoices" element={<InvoiceListPage />} />
            <Route path="/invoices/:id" element={<InvoiceDetailPage />} />

            <Route
              path="/upload"
              element={
                <ProtectedRoute allowedRoles={['ADMIN', 'ACCOUNTANT']}>
                  <UploadDropzonePage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/reconciliation"
              element={
                <ProtectedRoute allowedRoles={['ADMIN', 'ACCOUNTANT', 'OWNER']}>
                  <ReconciliationPage />
                </ProtectedRoute>
              }
            />

            <Route
              path="/admin/company"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <CompanySettingsPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/users"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <UsersPage />
                </ProtectedRoute>
              }
            />
            <Route
              path="/admin/audit-logs"
              element={
                <ProtectedRoute allowedRoles={['ADMIN']}>
                  <AuditLogsPage />
                </ProtectedRoute>
              }
            />
          </Route>

          <Route path="*" element={<Navigate to="/reports" replace />} />
        </Routes>
      </AuthProvider>
    </BrowserRouter>
  );
}

export default App;
