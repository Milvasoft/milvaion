import { lazy, Suspense } from 'react'
import { SkeletonCard } from './components/Skeleton'
import { BrowserRouter as Router, Routes, Route, Navigate, useLocation, useParams, useSearchParams } from 'react-router-dom'
import { ThemeProvider } from './contexts/ThemeContext'
import { BrandingProvider } from './contexts/BrandingContext'
import Layout from './components/Layout'
import { ProjectProvider } from './contexts/ProjectContext'
import ProtectedRoute from './components/ProtectedRoute'
import Login from './pages/Login/Login'
import AuthCallback from './pages/Auth/AuthCallback'
import ApprovalLink from './pages/Approvals/ApprovalLink'
import Setup from './pages/Setup/Setup'
import { LEGACY_SETTINGS_ROUTES, settingsPath } from './pages/Settings/settingsSections'
import useWorkflowViewMode from './hooks/useWorkflowViewMode'
import { wantsClassic } from './pages/Workflows/Workspace/workspace'

/*
 * Pages are loaded on demand. Imported statically they all landed in one bundle,
 * and the heavy dependencies came with them - opening the dashboard downloaded
 * the workflow canvas (@xyflow/react) and the report charts (recharts) too.
 *
 * Login and Layout stay eager: both are needed for the first paint, so deferring
 * them would only lengthen the blank screen.
 */
const AdminDashboard = lazy(() => import('./pages/Admin/Monitoring'))
const CronScheduleVsActualReport = lazy(() => import('./pages/Reports/CronScheduleVsActualReport'))
const Dashboard = lazy(() => import('./pages/Dashboard/Dashboard'))
const ExecutionList = lazy(() => import('./pages/Executions/ExecutionList'))
const FailedOccurrenceDetail = lazy(() => import('./pages/FailedOccurrences/FailedOccurrenceDetail'))
const FailedOccurrenceList = lazy(() => import('./pages/FailedOccurrences/FailedOccurrenceList'))
const FailureRateTrendReport = lazy(() => import('./pages/Reports/FailureRateTrendReport'))
const ImportPage = lazy(() => import('./pages/Import/ImportPage'))
const JobDetail = lazy(() => import('./pages/Jobs/JobDetail'))
const JobForm = lazy(() => import('./pages/Jobs/JobForm'))
const JobHealthScoreReport = lazy(() => import('./pages/Reports/JobHealthScoreReport'))
const JobList = lazy(() => import('./pages/Jobs/JobList'))
const LogList = lazy(() => import('./pages/LogViewer/LogList'))
const OccurrenceDetail = lazy(() => import('./pages/Occurrences/OccurrenceDetail'))
const PercentileDurationsReport = lazy(() => import('./pages/Reports/PercentileDurationsReport'))
const Profile = lazy(() => import('./pages/Profile/Profile'))
const ReportDashboard = lazy(() => import('./pages/Reports/ReportDashboard'))
const SettingsHub = lazy(() => import('./pages/Settings/SettingsHub'))
const Tags = lazy(() => import('./pages/Tags'))
const CalendarList = lazy(() => import('./pages/Calendars/CalendarList'))
const AiUsage = lazy(() => import('./pages/AiUsage/AiUsage'))
const AssistantPage = lazy(() => import('./pages/Assistant/AssistantPage'))
const AiEvalList = lazy(() => import('./pages/AiEvals/AiEvalList'))
const AiEvalDataset = lazy(() => import('./pages/AiEvals/AiEvalDataset'))
const TopSlowJobsReport = lazy(() => import('./pages/Reports/TopSlowJobsReport'))
const UpcomingExecutions = lazy(() => import('./pages/UpcomingExecutions/UpcomingExecutions'))
const WorkerList = lazy(() => import('./pages/Workers/WorkerList'))
const WorkerDetail = lazy(() => import('./pages/Workers/WorkerDetail'))
const WorkerThroughputReport = lazy(() => import('./pages/Reports/WorkerThroughputReport'))
const WorkerUtilizationTrendReport = lazy(() => import('./pages/Reports/WorkerUtilizationTrendReport'))
const WorkflowBuilder = lazy(() => import('./pages/Workflows/WorkflowBuilder/WorkflowBuilder'))
const WorkflowDetail = lazy(() => import('./pages/Workflows/WorkflowDetail'))
const WorkflowDurationTrendReport = lazy(() => import('./pages/Reports/WorkflowDurationTrendReport'))
const WorkflowList = lazy(() => import('./pages/Workflows/WorkflowList'))
const ApprovalInbox = lazy(() => import('./pages/Approvals/ApprovalInbox'))
const WorkflowTemplates = lazy(() => import('./pages/Workflows/WorkflowTemplates'))
const RunRedirect = lazy(() => import('./pages/Workflows/RunRedirect'))
const WorkflowRunDetail = lazy(() => import('./pages/Workflows/WorkflowRunDetail'))
const WorkflowWorkspace = lazy(() => import('./pages/Workflows/Workspace/WorkflowWorkspace'))
const WorkflowStepBottleneckReport = lazy(() => import('./pages/Reports/WorkflowStepBottleneckReport'))
const WorkflowSuccessRateReport = lazy(() => import('./pages/Reports/WorkflowSuccessRateReport'))
// Public pages of a workflow: opened by visitors without an account.
const PublicForm = lazy(() => import('./pages/PublicPages/PublicForm'))
const PublicChat = lazy(() => import('./pages/PublicPages/PublicChat'))
const PublicApp = lazy(() => import('./pages/Apps/PublicApp'))
const AppList = lazy(() => import('./pages/Apps/AppList'))
const AppDesigner = lazy(() => import('./pages/Apps/AppDesigner'))

/**
 * Shown while a page chunk is downloading.
 *
 * Invisible on a local network; on a slow connection it is the difference between
 * a blank screen and something that looks like it is working.
 */
function PageFallback() {
  return (
    <div className="page">
      <SkeletonCard lines={6} />
    </div>
  )
}

/**
 * A workflow page: the workspace, or the classic page when the user chose the classic view in
 * their profile (or the address asks for it once with ?view=classic). Both answer to the same
 * addresses, so links work whichever view is chosen.
 */
function WorkflowPage({ classic }) {
  const [viewMode] = useWorkflowViewMode()
  const [searchParams] = useSearchParams()

  if (wantsClassic(viewMode, searchParams.get('view'))) return classic

  return <WorkflowWorkspace />
}

/** The form editor lived here; its links now open the builder. */
function WorkflowEditRedirect() {
  const { id } = useParams()

  return <Navigate to={`/workflows/${id}/builder`} replace />
}

/**
 * A page that moved into the settings hub. Its old address keeps working for bookmarks and
 * for links in older alerts and documents; the query and hash go along.
 */
function LegacySettingsRedirect({ section }) {
  const { search, hash } = useLocation()

  return <Navigate to={`${settingsPath(section)}${search}${hash}`} replace />
}

function App() {
  const basename = (window.__FULOW_CONFIG__?.basePath ?? import.meta.env.VITE_BASE_PATH ?? '/') || '/'
  return (
    <ThemeProvider>
      <BrandingProvider>
      <Router basename={basename}>
        <Routes>
          <Route path="/login" element={<Login />} />
          <Route path="/auth/callback" element={<AuthCallback />} />
          <Route path="/approvals/link" element={<ApprovalLink />} />
          <Route path="/setup" element={<Setup />} />
          <Route path="/f/:token" element={<Suspense fallback={null}><PublicForm /></Suspense>} />
          <Route path="/c/:token" element={<Suspense fallback={null}><PublicChat /></Suspense>} />
          <Route path="/a/:token" element={<Suspense fallback={null}><PublicApp /></Suspense>} />

          <Route
            path="/*"
            element={
              <ProtectedRoute>
                <ProjectProvider>
                <Layout>
                  <Suspense fallback={<PageFallback />}>
                    <Routes>
                      <Route path="/" element={<Navigate to="/dashboard" replace />} />
                      <Route path="/dashboard" element={<Dashboard />} />
                      <Route path="/jobs" element={<JobList />} />
                      <Route path="/import" element={<ImportPage />} />
                      <Route path="/jobs/new" element={<JobForm />} />
                      <Route path="/jobs/:id" element={<JobDetail />} />
                      <Route path="/jobs/:id/edit" element={<JobForm />} />
                      <Route path="/occurrences/:id" element={<OccurrenceDetail />} />
                      <Route path="/executions" element={<ExecutionList />} />
                      <Route path="/logs" element={<LogList />} />
                      <Route path="/upcoming" element={<UpcomingExecutions />} />
                      <Route path="/workers" element={<WorkerList />} />
                      <Route path="/workers/:id" element={<WorkerDetail />} />
                      <Route path="/tags" element={<Tags />} />
                      <Route path="/calendars" element={<CalendarList />} />
                      <Route path="/apps" element={<AppList />} />
                      <Route path="/apps/:id" element={<AppDesigner />} />
                      <Route path="/ai-usage" element={<AiUsage />} />
                      <Route path="/assistant" element={<AssistantPage />} />
                      <Route path="/assistant/:conversationId" element={<AssistantPage />} />
                      <Route path="/ai-evals" element={<AiEvalList />} />
                      <Route path="/ai-evals/:id" element={<AiEvalDataset />} />
                      <Route path="/failed-executions" element={<FailedOccurrenceList />} />
                      <Route path="/failed-executions/:id" element={<FailedOccurrenceDetail />} />
                      <Route path="/admin" element={<AdminDashboard />} />
                      <Route path="/settings" element={<SettingsHub />} />
                      <Route path="/settings/:section" element={<SettingsHub />} />
                      {Object.entries(LEGACY_SETTINGS_ROUTES).map(([path, section]) => (
                        <Route key={path} path={path} element={<LegacySettingsRedirect section={section} />} />
                      ))}
                      <Route path="/profile" element={<Profile />} />
                      <Route path="/approvals" element={<ApprovalInbox />} />
                      <Route path="/workflow-runs/:runId" element={<RunRedirect />} />
                      <Route path="/workflows" element={<WorkflowList />} />
                      <Route path="/workflows/templates" element={<WorkflowTemplates />} />
                      <Route path="/workflows/new" element={<Navigate to="/workflows/new/builder" replace />} />
                      <Route path="/workflows/new/builder" element={<WorkflowPage classic={<WorkflowBuilder />} />} />
                      <Route path="/workflows/:id" element={<WorkflowPage classic={<WorkflowDetail />} />} />
                      <Route path="/workflows/:id/edit" element={<WorkflowEditRedirect />} />
                      <Route path="/workflows/:id/builder" element={<WorkflowPage classic={<WorkflowBuilder />} />} />
                      <Route path="/workflows/:id/runs/:runId" element={<WorkflowPage classic={<WorkflowRunDetail />} />} />
                      <Route path="/reports" element={<ReportDashboard />} />
                      <Route path="/reports/failureratetrend" element={<FailureRateTrendReport />} />
                      <Route path="/reports/percentiledurations" element={<PercentileDurationsReport />} />
                      <Route path="/reports/topslowjobs" element={<TopSlowJobsReport />} />
                      <Route path="/reports/workerthroughput" element={<WorkerThroughputReport />} />
                      <Route path="/reports/workerutilizationtrend" element={<WorkerUtilizationTrendReport />} />
                      <Route path="/reports/cronschedulevsactual" element={<CronScheduleVsActualReport />} />
                      <Route path="/reports/jobhealthscore" element={<JobHealthScoreReport />} />
                      <Route path="/reports/workflowsuccessrate" element={<WorkflowSuccessRateReport />} />
                      <Route path="/reports/workflowstepbottleneck" element={<WorkflowStepBottleneckReport />} />
                      <Route path="/reports/workflowdurationtrend" element={<WorkflowDurationTrendReport />} />

                      <Route path="*" element={<Navigate to="/dashboard" replace />} />
                    </Routes>
                  </Suspense>
                </Layout>
                </ProjectProvider>
              </ProtectedRoute>
            }
          />
        </Routes>
      </Router>
      </BrandingProvider>
    </ThemeProvider>
  )
}

export default App
