using System;
using UnityEngine;
using UnityEngine.UI;
using System.Collections;
using System.Collections.Generic;

public class PagesFlip : MonoBehaviour
{
    [Header("Settings")]
    [SerializeField] private float duration = 0.6f;

    [Header("Pages")]
    [SerializeField] private List<RectTransform> pages;

    [Header("Buttons")]
    [SerializeField] private Button BackBtn;
    [SerializeField] private Button NextBtn;

    private int index = 0;
    private bool flipping;

    private void OnEnable()
    {
        BackBtn?.onClick.AddListener(Back);
        NextBtn?.onClick.AddListener(Next);
    }

    private void OnDisable()
    {
        BackBtn?.onClick.RemoveListener(Back);
        NextBtn?.onClick.RemoveListener(Next);
        StopAllCoroutines();
        flipping = false;
    }

    private void Start()
    {
        if (pages == null || pages.Count == 0) return;

        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].localRotation = Quaternion.identity;
        }
        for (int i = pages.Count - 1; i >= 0; i--)
        {
            pages[i].SetAsLastSibling();
        }
    }

    private void UpdateButtons()
    {
        if (BackBtn) BackBtn.interactable = !flipping && index > 0;

        if (NextBtn) NextBtn.interactable = !flipping && index < pages.Count;
    }

    private void Next()
    {
        if(flipping || index>=pages.Count) return;

        StartCoroutine(FlipNext());
    }

    private IEnumerator FlipNext()
    {
        flipping = true;
        UpdateButtons();

        RectTransform page = pages[index];
        page.SetAsLastSibling();

        yield return RotatePage(page, 0f, 180f);
        index++;

        flipping = false;
        UpdateButtons();
    }

    private IEnumerator RotatePage(RectTransform page, float v1, float v2)
    {
        float time = 0f;
        while (time < duration)
        {
            time += Time.deltaTime;
            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(time / duration));

            float angle = Mathf.Lerp(v1, v2, t);

            page.localRotation = Quaternion.Euler(0f, angle, 0f);
            yield return null;
        }

        page.localRotation = Quaternion.Euler(0f, v2, 0f);
    }

    private void Back()
    {
        if (flipping || index <= 0) return;

        StartCoroutine(FlipBackward());
    }

    private IEnumerator FlipBackward()
    {
        flipping = true;
        UpdateButtons();

        index--;

        RectTransform page = pages[index];
        page.SetAsLastSibling();

        yield return RotatePage(page, -180, 0f);

        flipping = false;
        UpdateButtons();
    }
}