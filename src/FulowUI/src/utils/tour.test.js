import { beforeEach, describe, expect, it, vi } from 'vitest'

const post = vi.hoisted(() => vi.fn())
vi.mock('../services/api', () => ({ default: { post } }))

const { tourFetch } = await import('./tour')

describe('tourFetch', () => {
  beforeEach(() => { post.mockReset() })

  it("sends Klavoz's call to the API and answers with the step alone", async () => {
    post.mockResolvedValue({ isSuccess: true, data: { target: 'e1', text: 'Open Workflows.' } })

    const response = await tourFetch('/klavoz/v1/tour/next', { method: 'POST', body: '{"goal":"create a workflow"}' })

    expect(post).toHaveBeenCalledWith('/aiassistant/tour/next', { goal: 'create a workflow' }, { signal: undefined })
    expect(await response.json()).toEqual({ target: 'e1', text: 'Open Workflows.' })
  })

  it("passes the API's message on as the error", async () => {
    post.mockRejectedValue({ response: { data: { messages: [{ message: 'Choose an AI connection.' }] } } })

    const response = await tourFetch('/klavoz/v1/tour/next', { body: '{}' })

    expect(response.ok).toBe(false)
    expect(await response.json()).toEqual({ error: 'Choose an AI connection.' })
  })

  it('lets a cancelled call fail', async () => {
    const controller = new AbortController()
    controller.abort()
    post.mockRejectedValue(new Error('canceled'))

    await expect(tourFetch('/klavoz/v1/tour/next', { body: '{}', signal: controller.signal })).rejects.toThrow('canceled')
  })
})
