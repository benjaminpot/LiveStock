using UnityEngine;

public class MainMenuController : MonoBehaviour
{
    [SerializeField] private GameObject mainMenuUI;
    [SerializeField] private GameObject connectionUI;

    private void Start()
    {
        mainMenuUI.SetActive(true);
        connectionUI.SetActive(false);
    }

    public void OnPlayClicked()
    {
        mainMenuUI.SetActive(false);
        connectionUI.SetActive(true);
    }

    public void OnBackClicked()
    {
        connectionUI.SetActive(false);
        mainMenuUI.SetActive(true);
    }
}
