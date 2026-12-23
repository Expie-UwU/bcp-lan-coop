using System;
using System.Reflection;
using ClockStone;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace BcpLanCoop
{
    public sealed class SpeedControlHud
    {
        private static readonly int[] SpeedOptions = new int[] { 1, 2, 3, 5 };

        private PauseButton _pauseButton;
        private Canvas _topCanvas;
        private RectTransform _topCanvasRect;
        private GameObject _root;
        private RectTransform _buttonRect;
        private Button _mainButton;
        private TextMeshProUGUI _mainTmpLabel;
        private Text _mainUiLabel;
        private Image _mainAccentBar;

        private RectTransform _chevronRect;
        private Image _chevronLeftBar;
        private Image _chevronRightBar;

        private GameObject _dropdownObj;
        private RectTransform _dropdownRect;
        private CanvasGroup _dropdownCanvasGroup;
        private readonly Button[] _optionButtons = new Button[SpeedOptions.Length];
        private readonly Image[] _optionIndicators = new Image[SpeedOptions.Length];
        private readonly TextMeshProUGUI[] _optionTmpLabels = new TextMeshProUGUI[SpeedOptions.Length];
        private readonly Text[] _optionUiLabels = new Text[SpeedOptions.Length];
        private readonly Vector3[] _corners = new Vector3[4];

        private TMP_FontAsset _portalFont;
        private Material _portalFontMaterial;
        private Font _fallbackFont;

        private Action<int> _onSelectSpeed;
        private float _nextAttachAttemptTime;
        private int _lastAppliedSpeed = -1;
        private bool _isOpen;
        private float _animProgress;
        private int _openedFrame = -1;

        private static readonly Color PanelBgColor = new Color(0.06f, 0.1f, 0.14f, 0.96f);
        private static readonly Color BorderColor = new Color(0f, 0.78f, 1f, 0.8f);
        private static readonly Color RowNormalColor = new Color(0.07f, 0.13f, 0.18f, 0.95f);
        private static readonly Color RowHighlightColor = new Color(0.11f, 0.22f, 0.31f, 1f);
        private static readonly Color RowPressedColor = new Color(0.05f, 0.35f, 0.48f, 1f);
        private static readonly Color RowActiveBgColor = new Color(0.09f, 0.2f, 0.29f, 1f);

        public void Update(int currentSpeed, Action<int> onSelectSpeed)
        {
            _onSelectSpeed = onSelectSpeed;

            if (!SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                if (_root != null || _dropdownObj != null)
                {
                    Destroy();
                }
                return;
            }

            if (_root == null || _pauseButton == null)
            {
                if (Time.unscaledTime >= _nextAttachAttemptTime)
                {
                    _nextAttachAttemptTime = Time.unscaledTime + 0.35f;
                    TryAttachToPauseHud(currentSpeed);
                }
                if (_root == null || _pauseButton == null)
                {
                    return;
                }
            }

            bool pauseVisible = _pauseButton.gameObject.activeInHierarchy;
            if (_root.activeSelf != pauseVisible)
            {
                _root.SetActive(pauseVisible);
            }

            if (!pauseVisible)
            {
                if (_isOpen || (_dropdownObj != null && _dropdownObj.activeSelf))
                {
                    SetDropdownOpen(false, true);
                }
                return;
            }

            if (currentSpeed != _lastAppliedSpeed)
            {
                RefreshVisuals(currentSpeed);
            }

            if (_isOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                SetDropdownOpen(false, false);
            }

            if (_isOpen && Time.frameCount != _openedFrame && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)))
            {
                Vector2 mousePos = Input.mousePosition;
                Camera cam = GetCanvasCamera();
                bool onButton = _buttonRect != null && RectTransformUtility.RectangleContainsScreenPoint(_buttonRect, mousePos, cam);
                bool onDropdown = _dropdownRect != null && RectTransformUtility.RectangleContainsScreenPoint(_dropdownRect, mousePos, cam);
                if (!onButton && !onDropdown)
                {
                    SetDropdownOpen(false, false);
                }
            }

            UpdateDropdownAnimation();
            if (_dropdownObj != null && _dropdownObj.activeSelf)
            {
                UpdateDropdownPosition(_animProgress);
            }
        }

        public void RefreshVisuals(int currentSpeed)
        {
            _lastAppliedSpeed = currentSpeed;
            Color accent = GetSpeedColor(currentSpeed);
            string mainText = string.Format("{0}x", currentSpeed);

            if (_mainTmpLabel != null)
            {
                _mainTmpLabel.text = mainText;
                _mainTmpLabel.color = Color.black;
            }
            if (_mainUiLabel != null)
            {
                _mainUiLabel.text = mainText;
                _mainUiLabel.color = Color.black;
            }
            if (_mainAccentBar != null)
            {
                _mainAccentBar.color = accent;
            }

            for (int i = 0; i < SpeedOptions.Length; i++)
            {
                int optSpeed = SpeedOptions[i];
                bool selected = optSpeed == currentSpeed;
                Color optColor = GetSpeedColor(optSpeed);
                string optText = string.Format("{0}x", optSpeed);

                if (_optionButtons[i] != null)
                {
                    ColorBlock cb = _optionButtons[i].colors;
                    cb.normalColor = selected ? RowActiveBgColor : RowNormalColor;
                    _optionButtons[i].colors = cb;
                }

                if (_optionIndicators[i] != null)
                {
                    _optionIndicators[i].color = selected ? optColor : new Color(optColor.r, optColor.g, optColor.b, 0.25f);
                }

                if (_optionTmpLabels[i] != null)
                {
                    _optionTmpLabels[i].text = optText;
                    _optionTmpLabels[i].color = selected ? optColor : new Color(0.86f, 0.92f, 0.96f, 1f);
                    _optionTmpLabels[i].fontStyle = selected ? FontStyles.Bold : FontStyles.Normal;
                }

                if (_optionUiLabels[i] != null)
                {
                    _optionUiLabels[i].text = optText;
                    _optionUiLabels[i].color = selected ? optColor : new Color(0.86f, 0.92f, 0.96f, 1f);
                    _optionUiLabels[i].fontStyle = selected ? FontStyle.Bold : FontStyle.Normal;
                }
            }
        }

        public void Destroy()
        {
            if (_dropdownObj != null)
            {
                UnityEngine.Object.Destroy(_dropdownObj);
                _dropdownObj = null;
            }
            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root);
                _root = null;
            }
            _dropdownRect = null;
            _dropdownCanvasGroup = null;
            _buttonRect = null;
            _mainButton = null;
            _mainTmpLabel = null;
            _mainUiLabel = null;
            _mainAccentBar = null;
            _chevronRect = null;
            _chevronLeftBar = null;
            _chevronRightBar = null;
            _pauseButton = null;
            _topCanvas = null;
            _topCanvasRect = null;
            _isOpen = false;
            _animProgress = 0f;
            _lastAppliedSpeed = -1;
        }

        private void TryAttachToPauseHud(int currentSpeed)
        {
            if (_root != null || _dropdownObj != null)
            {
                Destroy();
            }

            PauseButton pauseBtn = UnityEngine.Object.FindFirstObjectByType<PauseButton>();
            if (pauseBtn == null || pauseBtn.transform.parent == null)
            {
                return;
            }

            Canvas parentCanvas = pauseBtn.GetComponentInParent<Canvas>();
            if (parentCanvas == null || parentCanvas.rootCanvas == null)
            {
                return;
            }

            _topCanvas = parentCanvas.rootCanvas;
            if (_topCanvas == null)
            {
                return;
            }

            _pauseButton = pauseBtn;
            _topCanvasRect = _topCanvas.GetComponent<RectTransform>();

            ResolveFonts(pauseBtn.transform.parent);

            GameObject clone = UnityEngine.Object.Instantiate(pauseBtn.gameObject, pauseBtn.transform.parent);
            clone.name = "BcpCoopSpeedButton";
            _root = clone;
            _buttonRect = clone.GetComponent<RectTransform>();

            StripGameComponents(clone);

            for (int i = clone.transform.childCount - 1; i >= 0; i--)
            {
                UnityEngine.Object.DestroyImmediate(clone.transform.GetChild(i).gameObject);
            }

            Graphic[] graphics = clone.GetComponents<Graphic>();
            for (int i = 0; i < graphics.Length; i++)
            {
                graphics[i].raycastTarget = true;
            }

            _mainButton = clone.GetComponent<Button>();
            if (_mainButton == null)
            {
                _mainButton = clone.AddComponent<Button>();
            }
            Image bgImg = clone.GetComponent<Image>();
            if (bgImg != null)
            {
                _mainButton.targetGraphic = bgImg;
            }
            _mainButton.interactable = true;
            _mainButton.onClick = new Button.ButtonClickedEvent();
            _mainButton.onClick.AddListener(new UnityAction(ToggleDropdown));

            RectTransform pauseRect = pauseBtn.GetComponent<RectTransform>();
            PositionLeftOfPause(pauseRect, _buttonRect);

            CreateMainLabel(clone.transform);
            CreateDropdownMenu(_topCanvas.transform);
            SetDropdownOpen(false, true);
            RefreshVisuals(currentSpeed);
        }

        private static void StripGameComponents(GameObject clone)
        {
            MonoBehaviour[] mbs = clone.GetComponentsInChildren<MonoBehaviour>(true);
            Assembly gameAsm = typeof(PauseButton).Assembly;
            for (int i = 0; i < mbs.Length; i++)
            {
                MonoBehaviour mb = mbs[i];
                if (mb == null) continue;
                if (mb.GetType().Assembly == gameAsm)
                {
                    UnityEngine.Object.DestroyImmediate(mb);
                }
            }
        }

        private static void PositionLeftOfPause(RectTransform pauseRect, RectTransform cloneRect)
        {
            if (pauseRect == null || cloneRect == null) return;

            Transform parent = pauseRect.parent;
            if (parent != null && parent.GetComponent<HorizontalLayoutGroup>() != null)
            {
                int pauseIdx = pauseRect.GetSiblingIndex();
                cloneRect.SetSiblingIndex(pauseIdx);
                cloneRect.localScale = pauseRect.localScale;
                return;
            }

            cloneRect.anchorMin = pauseRect.anchorMin;
            cloneRect.anchorMax = pauseRect.anchorMax;
            cloneRect.pivot = pauseRect.pivot;
            cloneRect.sizeDelta = pauseRect.sizeDelta;
            cloneRect.localScale = pauseRect.localScale;

            float width = Mathf.Max(pauseRect.rect.width, pauseRect.sizeDelta.x);
            if (width < 24f) width = 48f;
            float gap = 8f;
            cloneRect.anchoredPosition = new Vector2(pauseRect.anchoredPosition.x - (width + gap), pauseRect.anchoredPosition.y);
        }

        private void ResolveFonts(Transform hudParent)
        {
            if (_portalFont == null)
            {
                Canvas c = hudParent.GetComponentInParent<Canvas>();
                TextMeshProUGUI tmp = c != null
                    ? c.GetComponentInChildren<TextMeshProUGUI>(true)
                    : UnityEngine.Object.FindFirstObjectByType<TextMeshProUGUI>();
                if (tmp != null && tmp.font != null)
                {
                    _portalFont = tmp.font;
                    _portalFontMaterial = tmp.fontSharedMaterial;
                }
            }

            if (_fallbackFont == null)
            {
                _fallbackFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_fallbackFont == null)
                {
                    _fallbackFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
                if (_fallbackFont == null)
                {
                    Text existing = UnityEngine.Object.FindFirstObjectByType<Text>();
                    if (existing != null)
                    {
                        _fallbackFont = existing.font;
                    }
                }
            }
        }

        private void CreateMainLabel(Transform buttonTransform)
        {
            GameObject accentGo = new GameObject("SpeedAccentBar", new Type[] { typeof(RectTransform), typeof(Image) });
            accentGo.transform.SetParent(buttonTransform, false);
            RectTransform accentRt = accentGo.GetComponent<RectTransform>();
            accentRt.anchorMin = new Vector2(0.12f, 0f);
            accentRt.anchorMax = new Vector2(0.88f, 0f);
            accentRt.pivot = new Vector2(0.5f, 0f);
            accentRt.anchoredPosition = new Vector2(0f, 3f);
            accentRt.sizeDelta = new Vector2(0f, 2.5f);
            _mainAccentBar = accentGo.GetComponent<Image>();
            _mainAccentBar.raycastTarget = false;

            GameObject labelGo = new GameObject("SpeedLabel", new Type[] { typeof(RectTransform) });
            labelGo.transform.SetParent(buttonTransform, false);
            RectTransform labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = new Vector2(2f, 4f);
            labelRt.offsetMax = new Vector2(-12f, -2f);

            if (_portalFont != null)
            {
                TextMeshProUGUI tmp = labelGo.AddComponent<TextMeshProUGUI>();
                tmp.font = _portalFont;
                if (_portalFontMaterial != null)
                {
                    tmp.fontSharedMaterial = _portalFontMaterial;
                }
                tmp.alignment = TextAlignmentOptions.Center;
                tmp.enableAutoSizing = true;
                tmp.fontSizeMin = 16f;
                tmp.fontSizeMax = 30f;
                tmp.fontStyle = FontStyles.Bold;
                tmp.raycastTarget = false;
                _mainTmpLabel = tmp;
            }
            else
            {
                Text txt = labelGo.AddComponent<Text>();
                txt.font = _fallbackFont;
                txt.alignment = TextAnchor.MiddleCenter;
                txt.resizeTextForBestFit = true;
                txt.resizeTextMinSize = 16;
                txt.resizeTextMaxSize = 30;
                txt.fontStyle = FontStyle.Bold;
                txt.raycastTarget = false;
                _mainUiLabel = txt;
            }

            CreateChevronIcon(buttonTransform);
        }

        private void CreateChevronIcon(Transform buttonTransform)
        {
            GameObject chevGo = new GameObject("SpeedChevron", new Type[] { typeof(RectTransform) });
            chevGo.transform.SetParent(buttonTransform, false);
            _chevronRect = chevGo.GetComponent<RectTransform>();
            _chevronRect.anchorMin = new Vector2(1f, 0.5f);
            _chevronRect.anchorMax = new Vector2(1f, 0.5f);
            _chevronRect.pivot = new Vector2(0.5f, 0.5f);
            _chevronRect.anchoredPosition = new Vector2(-10f, 0f);
            _chevronRect.sizeDelta = new Vector2(10f, 10f);

            GameObject leftGo = new GameObject("BarLeft", new Type[] { typeof(RectTransform), typeof(Image) });
            leftGo.transform.SetParent(chevGo.transform, false);
            RectTransform leftRt = leftGo.GetComponent<RectTransform>();
            leftRt.anchorMin = new Vector2(0.5f, 0.5f);
            leftRt.anchorMax = new Vector2(0.5f, 0.5f);
            leftRt.pivot = new Vector2(0.5f, 0.5f);
            leftRt.anchoredPosition = new Vector2(-2.1f, 0f);
            leftRt.sizeDelta = new Vector2(6f, 2f);
            leftRt.localRotation = Quaternion.Euler(0f, 0f, -45f);
            _chevronLeftBar = leftGo.GetComponent<Image>();
            _chevronLeftBar.color = new Color(0.1f, 0.12f, 0.15f, 0.9f);
            _chevronLeftBar.raycastTarget = false;

            GameObject rightGo = new GameObject("BarRight", new Type[] { typeof(RectTransform), typeof(Image) });
            rightGo.transform.SetParent(chevGo.transform, false);
            RectTransform rightRt = rightGo.GetComponent<RectTransform>();
            rightRt.anchorMin = new Vector2(0.5f, 0.5f);
            rightRt.anchorMax = new Vector2(0.5f, 0.5f);
            rightRt.pivot = new Vector2(0.5f, 0.5f);
            rightRt.anchoredPosition = new Vector2(2.1f, 0f);
            rightRt.sizeDelta = new Vector2(6f, 2f);
            rightRt.localRotation = Quaternion.Euler(0f, 0f, 45f);
            _chevronRightBar = rightGo.GetComponent<Image>();
            _chevronRightBar.color = new Color(0.1f, 0.12f, 0.15f, 0.9f);
            _chevronRightBar.raycastTarget = false;
        }

        private void CreateDropdownMenu(Transform canvasRootTransform)
        {
            float baseW = _buttonRect != null ? Mathf.Max(_buttonRect.rect.width, _buttonRect.sizeDelta.x) : 54f;
            float panelW = Mathf.Max(baseW + 28f, 92f);
            float panelH = 15f + SpeedOptions.Length * 32f + (SpeedOptions.Length - 1) * 3f;

            _dropdownObj = new GameObject("BcpCoopSpeedDropdown", new Type[] {
                typeof(RectTransform),
                typeof(CanvasGroup),
                typeof(Image),
                typeof(Outline)
            });
            _dropdownObj.transform.SetParent(canvasRootTransform, false);
            _dropdownCanvasGroup = _dropdownObj.GetComponent<CanvasGroup>();
            _dropdownRect = _dropdownObj.GetComponent<RectTransform>();
            _dropdownRect.anchorMin = new Vector2(0.5f, 0.5f);
            _dropdownRect.anchorMax = new Vector2(0.5f, 0.5f);
            _dropdownRect.pivot = new Vector2(0.5f, 1f);
            _dropdownRect.sizeDelta = new Vector2(panelW, panelH);

            Image bg = _dropdownObj.GetComponent<Image>();
            bg.color = PanelBgColor;
            bg.raycastTarget = true;

            Outline outline = _dropdownObj.GetComponent<Outline>();
            outline.effectColor = BorderColor;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            GameObject topStrip = new GameObject("ApertureTopStrip", new Type[] { typeof(RectTransform), typeof(Image) });
            topStrip.transform.SetParent(_dropdownObj.transform, false);
            RectTransform stripRt = topStrip.GetComponent<RectTransform>();
            stripRt.anchorMin = new Vector2(0f, 1f);
            stripRt.anchorMax = new Vector2(1f, 1f);
            stripRt.pivot = new Vector2(0.5f, 1f);
            stripRt.anchoredPosition = Vector2.zero;
            stripRt.sizeDelta = new Vector2(0f, 3f);
            Image stripImg = topStrip.GetComponent<Image>();
            stripImg.color = new Color(0f, 0.83f, 1f, 0.95f);
            stripImg.raycastTarget = false;

            GameObject listGo = new GameObject("SpeedOptionsList", new Type[] { typeof(RectTransform), typeof(VerticalLayoutGroup) });
            listGo.transform.SetParent(_dropdownObj.transform, false);
            RectTransform listRt = listGo.GetComponent<RectTransform>();
            listRt.anchorMin = Vector2.zero;
            listRt.anchorMax = Vector2.one;
            listRt.offsetMin = new Vector2(4f, 6f);
            listRt.offsetMax = new Vector2(-4f, -9f);

            VerticalLayoutGroup vlg = listGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 3f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            for (int i = 0; i < SpeedOptions.Length; i++)
            {
                CreateOptionRow(i, SpeedOptions[i], listGo.transform, 32f);
            }
        }

        private void CreateOptionRow(int index, int speedValue, Transform listParent, float rowHeight)
        {
            GameObject rowGo = new GameObject(string.Format("SpeedOption_{0}x", speedValue), new Type[] {
                typeof(RectTransform),
                typeof(Image),
                typeof(Button),
                typeof(LayoutElement)
            });
            rowGo.transform.SetParent(listParent, false);

            LayoutElement le = rowGo.GetComponent<LayoutElement>();
            le.preferredHeight = rowHeight;
            le.minHeight = rowHeight;

            Image img = rowGo.GetComponent<Image>();
            img.color = Color.white;
            img.raycastTarget = true;

            Button btn = rowGo.GetComponent<Button>();
            btn.targetGraphic = img;
            btn.transition = Selectable.Transition.ColorTint;
            ColorBlock cb = btn.colors;
            cb.normalColor = RowNormalColor;
            cb.highlightedColor = RowHighlightColor;
            cb.pressedColor = RowPressedColor;
            cb.selectedColor = RowHighlightColor;
            cb.colorMultiplier = 1f;
            cb.fadeDuration = 0.08f;
            btn.colors = cb;
            int capturedSpeed = speedValue;
            btn.onClick.AddListener(delegate() { SelectSpeed(capturedSpeed); });
            _optionButtons[index] = btn;

            GameObject indGo = new GameObject("ActiveIndicator", new Type[] { typeof(RectTransform), typeof(Image) });
            indGo.transform.SetParent(rowGo.transform, false);
            RectTransform indRt = indGo.GetComponent<RectTransform>();
            indRt.anchorMin = new Vector2(0f, 0.14f);
            indRt.anchorMax = new Vector2(0f, 0.86f);
            indRt.pivot = new Vector2(0f, 0.5f);
            indRt.anchoredPosition = new Vector2(2f, 0f);
            indRt.sizeDelta = new Vector2(3.5f, 0f);
            Image indImg = indGo.GetComponent<Image>();
            indImg.raycastTarget = false;
            _optionIndicators[index] = indImg;

            GameObject labelGo = new GameObject("Label", new Type[] { typeof(RectTransform) });
            labelGo.transform.SetParent(rowGo.transform, false);
            RectTransform labelRt = labelGo.GetComponent<RectTransform>();
            labelRt.anchorMin = Vector2.zero;
            labelRt.anchorMax = Vector2.one;
            labelRt.offsetMin = new Vector2(12f, 2f);
            labelRt.offsetMax = new Vector2(-8f, -2f);

            if (_portalFont != null)
            {
                TextMeshProUGUI tmp = labelGo.AddComponent<TextMeshProUGUI>();
                tmp.font = _portalFont;
                if (_portalFontMaterial != null)
                {
                    tmp.fontSharedMaterial = _portalFontMaterial;
                }
                tmp.alignment = TextAlignmentOptions.Left;
                tmp.fontSize = 18f;
                tmp.raycastTarget = false;
                _optionTmpLabels[index] = tmp;
            }
            else
            {
                Text txt = labelGo.AddComponent<Text>();
                txt.font = _fallbackFont;
                txt.alignment = TextAnchor.MiddleLeft;
                txt.fontSize = 16;
                txt.raycastTarget = false;
                _optionUiLabels[index] = txt;
            }
        }

        private Camera GetCanvasCamera()
        {
            if (_topCanvas == null || _topCanvas.renderMode == RenderMode.ScreenSpaceOverlay)
            {
                return null;
            }
            return _topCanvas.worldCamera;
        }

        private void UpdateDropdownPosition(float animProgress)
        {
            if (_buttonRect == null || _dropdownRect == null || _topCanvasRect == null)
            {
                return;
            }

            Camera cam = GetCanvasCamera();
            _buttonRect.GetWorldCorners(_corners);
            Vector2 c0 = RectTransformUtility.WorldToScreenPoint(cam, _corners[0]);
            Vector2 c1 = RectTransformUtility.WorldToScreenPoint(cam, _corners[1]);
            Vector2 c2 = RectTransformUtility.WorldToScreenPoint(cam, _corners[2]);
            Vector2 c3 = RectTransformUtility.WorldToScreenPoint(cam, _corners[3]);

            float centerX = 0.25f * (c0.x + c1.x + c2.x + c3.x);
            float centerY = 0.25f * (c0.y + c1.y + c2.y + c3.y);
            bool openDown = centerY >= Screen.height * 0.5f;
            float offsetY = Mathf.Lerp(2f, 6f, animProgress);

            Vector2 targetScreen;
            if (openDown)
            {
                _dropdownRect.pivot = new Vector2(0.5f, 1f);
                float minY = Mathf.Min(c0.y, c3.y);
                targetScreen = new Vector2(centerX, minY - offsetY);
            }
            else
            {
                _dropdownRect.pivot = new Vector2(0.5f, 0f);
                float maxY = Mathf.Max(c1.y, c2.y);
                targetScreen = new Vector2(centerX, maxY + offsetY);
            }

            Vector2 localPoint;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(_topCanvasRect, targetScreen, cam, out localPoint))
            {
                Rect canvasRect = _topCanvasRect.rect;
                float halfW = _dropdownRect.sizeDelta.x * 0.5f;
                float minX = canvasRect.xMin + halfW + 4f;
                float maxX = canvasRect.xMax - halfW - 4f;
                if (minX <= maxX)
                {
                    localPoint.x = Mathf.Clamp(localPoint.x, minX, maxX);
                }
                _dropdownRect.anchoredPosition = localPoint;
            }
        }

        private void ToggleDropdown()
        {
            SetDropdownOpen(!_isOpen, false);
        }

        private void SetDropdownOpen(bool open, bool immediate)
        {
            _isOpen = open;
            if (open)
            {
                _openedFrame = Time.frameCount;
            }

            if (_dropdownObj == null) return;

            if (open)
            {
                _dropdownObj.SetActive(true);
                if (_topCanvas != null)
                {
                    _dropdownObj.transform.SetSiblingIndex(_topCanvas.transform.childCount - 1);
                }
                UpdateDropdownPosition(_animProgress);
                if (_dropdownCanvasGroup != null)
                {
                    _dropdownCanvasGroup.interactable = true;
                    _dropdownCanvasGroup.blocksRaycasts = true;
                }
            }

            if (_chevronRect != null)
            {
                _chevronRect.localRotation = Quaternion.Euler(0f, 0f, open ? 180f : 0f);
            }

            if (immediate)
            {
                _animProgress = open ? 1f : 0f;
                ApplyDropdownVisualState();
            }
        }

        private void UpdateDropdownAnimation()
        {
            if (_dropdownObj == null) return;

            float target = _isOpen ? 1f : 0f;
            if (Mathf.Approximately(_animProgress, target))
            {
                if (!_isOpen && _dropdownObj.activeSelf)
                {
                    _dropdownObj.SetActive(false);
                }
                return;
            }

            _animProgress = StepTowards(_animProgress, target, Time.unscaledDeltaTime / 0.12f);
            ApplyDropdownVisualState();
        }

        private static float StepTowards(float current, float target, float maxDelta)
        {
            if (Mathf.Abs(target - current) <= maxDelta)
            {
                return target;
            }
            return current + Mathf.Sign(target - current) * maxDelta;
        }

        private void ApplyDropdownVisualState()
        {
            if (_dropdownCanvasGroup != null)
            {
                _dropdownCanvasGroup.alpha = _animProgress;
                bool active = _isOpen && _animProgress > 0.25f;
                _dropdownCanvasGroup.interactable = active;
                _dropdownCanvasGroup.blocksRaycasts = active;
            }

            UpdateDropdownPosition(_animProgress);

            if (!_isOpen && _animProgress <= 0.001f && _dropdownObj != null)
            {
                _dropdownObj.SetActive(false);
            }
        }

        private void SelectSpeed(int speed)
        {
            SetDropdownOpen(false, false);
            if (_onSelectSpeed != null)
            {
                _onSelectSpeed(speed);
            }
        }

        private static Color GetSpeedColor(int speed)
        {
            switch (speed)
            {
                case 2:
                    return new Color(0f, 0.83f, 1f, 1f);
                case 3:
                    return new Color(1f, 0.6f, 0.12f, 1f);
                case 5:
                    return new Color(1f, 0.35f, 0.12f, 1f);
                default:
                    return new Color(0.91f, 0.96f, 0.98f, 1f);
            }
        }
    }
}
