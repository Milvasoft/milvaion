import { useParams } from 'react-router-dom'
import Assistant from '../../components/Assistant'
import { useAssistantDock } from '../../contexts/AssistantDockContext'

/**
 * The assistant on a page of its own: the conversations beside the open one. When the assistant opens another page,
 * the conversation goes on in the dock there.
 */
function AssistantPage() {
  const { conversationId } = useParams()
  const { continueInDock } = useAssistantDock()

  return (
    <div className="page assistant-page">
      <Assistant variant="page" conversationId={conversationId ?? null} onNavigate={continueInDock} />
    </div>
  )
}

export default AssistantPage
