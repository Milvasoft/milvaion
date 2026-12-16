import { Suspense, lazy, useEffect, useMemo, useRef, useState } from 'react'
import PropTypes from 'prop-types'
import { useTranslation } from 'react-i18next'
import { load } from 'js-yaml'
import Icon from '../../../components/Icon'
import InfoTip from '../../../components/InfoTip'
import jobService from '../../../services/jobService'
import { docToYaml, yamlToDoc } from './workflowYaml'

const YamlCodeEditor = lazy(() => import('./YamlCodeEditor'))

// Typing settles for this long before the YAML is read into the canvas.
const APPLY_AFTER_MS = 500

const sameDoc = (a, b) => JSON.stringify(a) === JSON.stringify(b)

/** The job names a YAML text gives its steps, at any depth. */
function jobNamesIn(text) {
  const names = new Set()
  const walk = (steps) => {
    for (const step of Array.isArray(steps) ? steps : []) {
      if (typeof step?.job === 'string' && step.job) names.add(step.job)
      walk(step?.body?.steps)
    }
  }

  try {
    walk(load(text)?.spec?.steps)
  } catch {
    // Read again when it parses.
  }

  return names
}

/**
 * The workflow as YAML, in the milvaion/v1 format of the CLI, beside the canvas. What is typed goes into the canvas as
 * soon as it reads; until then the canvas keeps what it had and the lines with a problem are marked. An edit on the
 * canvas writes the YAML anew.
 *
 * @param {object} doc The workflow being edited.
 * @param {object[]} jobs The jobs the builder knows; others named in the YAML are looked up by name.
 * @param {(doc: object) => void} onApply Puts the document the YAML describes in place of the one being edited.
 * @param {(job: object) => void} onJobResolved A job found by its name, for the builder to know it.
 * @param {() => string} newTempId A temporary id for a new step at the top.
 */
function YamlView({ doc, jobs, onApply, onJobResolved, newTempId }) {
  const { t } = useTranslation('builder')
  const jobName = useMemo(() => {
    const names = new Map(jobs.map(j => [j.id, j.displayName]))

    return (id) => names.get(id)
  }, [jobs])

  const [text, setText] = useState(() => docToYaml(doc, jobName))
  const [problems, setProblems] = useState([])
  // The document the text stands for: a doc that differs came from the canvas, and the text is written anew.
  const shownRef = useRef(doc)
  const lookedUpRef = useRef(new Set())

  useEffect(() => {
    if (sameDoc(doc, shownRef.current)) return

    shownRef.current = doc
    setText(docToYaml(doc, jobName))
    setProblems([])
  }, [doc, jobName])

  // A job named that the builder does not know yet is looked up once; when found the text is read again.
  const [lookups, setLookups] = useState(0)

  useEffect(() => {
    const timer = setTimeout(() => {
      const known = new Set(jobs.map(j => j.displayName))
      const missing = [...jobNamesIn(text)].filter(name => !known.has(name) && !lookedUpRef.current.has(name))

      if (missing.length === 0) return

      missing.forEach(name => lookedUpRef.current.add(name))

      Promise.all(missing.map(name => jobService.getAll({ pageNumber: 1, rowCount: 20, searchTerm: name })
        .then(r => (r?.data?.data || r?.data || []).find(j => j.displayName === name))
        .catch(() => null)))
        .then(found => {
          found.filter(Boolean).forEach(job => onJobResolved(job))
          if (found.some(Boolean)) setLookups(n => n + 1)
        })
    }, APPLY_AFTER_MS)

    return () => clearTimeout(timer)
  }, [text, jobs, onJobResolved])

  useEffect(() => {
    if (sameDoc(doc, shownRef.current) && text === docToYaml(doc, jobName)) {
      setProblems([])
      return undefined
    }

    const timer = setTimeout(() => {
      const ids = new Map(jobs.map(j => [j.displayName, j.id]))
      const result = yamlToDoc(text, shownRef.current, { jobIdByName: name => ids.get(name), newTempId })

      if (result.errors) {
        setProblems(result.errors)
        return
      }

      setProblems([])

      if (!sameDoc(result.doc, shownRef.current)) {
        shownRef.current = result.doc
        onApply(result.doc)
      }
    }, APPLY_AFTER_MS)

    return () => clearTimeout(timer)
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text, lookups])

  const copy = () => navigator.clipboard?.writeText(text).catch(() => {})

  return (
    <div className="wfb-yaml">
      <div className="wfb-yaml-head">
        <span className="wfb-yaml-title">
          <InfoTip text={t('yaml.hint')} />
          {t('yaml.title')}
        </span>
        <span className={`wfb-yaml-state${problems.length > 0 ? ' has-problems' : ''}`} role="status">
          <Icon name={problems.length > 0 ? 'error' : 'check_circle'} size={15} />
          {problems.length > 0 ? t('yaml.problems', { count: problems.length }) : t('yaml.inSync')}
        </span>
        <button type="button" className="wfb-toolbar-btn" onClick={copy} title={t('yaml.copy')}>
          <Icon name="content_copy" size={15} /> {t('yaml.copy')}
        </button>
      </div>

      <div className="wfb-yaml-editor">
        <Suspense fallback={<textarea className="code-editor-fallback" value={text} onChange={e => setText(e.target.value)} spellCheck={false} aria-label={t('yaml.title')} />}>
          <YamlCodeEditor value={text} onChange={setText} problems={problems} ariaLabel={t('yaml.title')} />
        </Suspense>
      </div>

      {problems.length > 0 && (
        <ul className="wfb-yaml-problems">
          {problems.map((problem, index) => (
            <li key={index}>
              {problem.line != null && <span className="wfb-yaml-line">{t('yaml.line', { line: problem.line })}</span>}
              {problem.message}
            </li>
          ))}
        </ul>
      )}
    </div>
  )
}

YamlView.propTypes = {
  doc: PropTypes.object.isRequired,
  jobs: PropTypes.array.isRequired,
  onApply: PropTypes.func.isRequired,
  onJobResolved: PropTypes.func.isRequired,
  newTempId: PropTypes.func.isRequired,
}

export default YamlView
