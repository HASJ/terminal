// Copyright (c) Microsoft Corporation.
// Licensed under the MIT license.

#include "pch.h"

#include "../TerminalApp/TerminalPage.h"
#include "../TerminalApp/TerminalWindow.h"
#include "../TerminalApp/MinMaxCloseControl.h"
#include "../TerminalApp/TabRowControl.h"
#include "../TerminalApp/ShortcutActionDispatch.h"
#include "../TerminalApp/Tab.h"
#include "../TerminalApp/CommandPalette.h"
#include "../TerminalApp/ContentManager.h"
#include "CppWinrtTailored.h"

using namespace Microsoft::Console;
using namespace TerminalApp;
using namespace winrt::TerminalApp;
using namespace winrt::Microsoft::Terminal::Settings::Model;

using namespace WEX::Logging;
using namespace WEX::TestExecution;
using namespace WEX::Common;

using namespace winrt::Windows::ApplicationModel::DataTransfer;
using namespace winrt::Windows::Foundation::Collections;
using namespace winrt::Windows::System;
using namespace winrt::Windows::UI::Xaml;
using namespace winrt::Windows::UI::Xaml::Controls;
using namespace winrt::Windows::UI::Core;
using namespace winrt::Windows::UI::Text;

namespace winrt
{
    namespace MUX = Microsoft::UI::Xaml;
    namespace WUX = Windows::UI::Xaml;
    using IInspectable = Windows::Foundation::IInspectable;
}

namespace TerminalAppLocalTests
{
    // TODO:microsoft/terminal#3838:
    // Unfortunately, these tests _WILL NOT_ work in our CI. We're waiting for
    // an updated TAEF that will let us install framework packages when the test
    // package is deployed. Until then, these tests won't deploy in CI.

    class TabTests
    {
        // For this set of tests, we need to activate some XAML content. For
        // release builds, the application runs as a centennial application,
        // which lets us run full trust, and means that we need to use XAML
        // Islands to host our UI. However, in these tests, we don't really need
        // to run full trust - we just need to get some UI elements created. So
        // we can just rely on the normal UWP activation to create us.
        //
        // IMPORTANTLY! When tests need to make XAML objects, or do XAML things,
        // make sure to use RunOnUIThread. This helper will dispatch a lambda to
        // be run on the UI thread.

        BEGIN_TEST_CLASS(TabTests)
            TEST_CLASS_PROPERTY(L"RunAs", L"UAP")
            TEST_CLASS_PROPERTY(L"UAP:AppXManifest", L"TestHostAppXManifest.xml")
        END_TEST_CLASS()

        // These four tests act as canary tests. If one of them fails, then they
        // can help you identify if something much lower in the stack has
        // failed.
        TEST_METHOD(EnsureTestsActivate);
        TEST_METHOD(TryCreateConnectionType);
        TEST_METHOD(TryCreateXamlObjects);

        TEST_METHOD(TryInitializePage);

        TEST_METHOD(CreateSimpleTerminalXamlType);
        TEST_METHOD(CreateTerminalMuxXamlType);

        TEST_METHOD(CreateTerminalPage);

        TEST_METHOD(TryDuplicateBadTab);
        TEST_METHOD(TryDuplicateBadPane);

        TEST_METHOD(TryZoomPane);
        TEST_METHOD(MoveFocusFromZoomedPane);
        TEST_METHOD(CloseZoomedPane);

        TEST_METHOD(SwapPanes);

        TEST_METHOD(MovePaneSubtreeKeepsSplitRatios);
        TEST_METHOD(MovePaneWholeTreeKeepsSplitRatios);
        TEST_METHOD(BuildStartupActionsKeepsSplitRatios);

        TEST_METHOD(SplitterDragResizesSplit);
        TEST_METHOD(SplitterDragClampsToMinimumSize);
        TEST_METHOD(SplitterDragOnlyResizesOwningSplit);
        TEST_METHOD(SplitterDragCancelRestoresSplit);
        TEST_METHOD(SplitterFollowsPaneTreeChanges);

        TEST_METHOD(MergeTabIntoActivePane);
        TEST_METHOD(MergeTabAtRootLeft);
        TEST_METHOD(MergeTabAtRootRight);
        TEST_METHOD(MergeTabAtRootUp);
        TEST_METHOD(MergeTabAtRootDown);
        TEST_METHOD(PaneDropZones);
        TEST_METHOD(HeaderMergeZone);

        TEST_METHOD(MovePaneToNewTabAtIndex);
        TEST_METHOD(MovePaneSubtreeToNewTab);
        TEST_METHOD(MovePaneToOtherTab);
        TEST_METHOD(MovePaneToEdgeLeft);
        TEST_METHOD(MovePaneToEdgeRight);
        TEST_METHOD(MovePaneToEdgeUp);
        TEST_METHOD(MovePaneToEdgeDown);
        TEST_METHOD(PaneDragHandleFollowsPaneTreeChanges);

        TEST_METHOD(NextMRUTab);
        TEST_METHOD(VerifyCommandPaletteTabSwitcherOrder);

        TEST_METHOD(TestWindowRenameSuccessful);
        TEST_METHOD(TestWindowRenameFailure);

        TEST_METHOD(TestPreviewCommitScheme);
        TEST_METHOD(TestPreviewDismissScheme);
        TEST_METHOD(TestPreviewSchemeWhilePreviewing);

        TEST_METHOD(TestClampSwitchToTab);

        TEST_METHOD(TestNewTabArgsOverrideProfileSettings);

        TEST_CLASS_SETUP(ClassSetup)
        {
            return true;
        }

        TEST_METHOD_CLEANUP(MethodCleanup)
        {
            return true;
        }

    private:
        void _initializeTerminalPage(winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage>& page,
                                     CascadiaSettings initialSettings);
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> _commonSetup();
        void _createNestedSplitTree(winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage>& page);
        void _mergeTabAndVerify(const PaneAttachTarget& where);
        void _movePaneToEdgeAndVerify(const SplitDirection direction);
        static bool _hasDragHandle(const std::shared_ptr<Pane>& pane);
        winrt::com_ptr<winrt::TerminalApp::implementation::WindowProperties> _windowProperties;
        winrt::com_ptr<winrt::TerminalApp::implementation::ContentManager> _contentManager;
    };

    template<typename TFunction>
    void TestOnUIThread(const TFunction& function)
    {
        const auto result = RunOnUIThread(function);
        VERIFY_SUCCEEDED(result);
    }

    // Split ratios are stored as floats, and go through 1.0f - size when they
    // are created from a splitPane size, so don't compare them exactly.
    static bool SplitRatioIs(const float actual, const float expected)
    {
        return std::abs(actual - expected) < 0.001f;
    }

    void TabTests::EnsureTestsActivate()
    {
        // This test was originally used to ensure that XAML Islands was
        // initialized correctly. Now, it's used to ensure that the tests
        // actually deployed and activated. This test _should_ always pass.
        VERIFY_IS_TRUE(true);
    }

    void TabTests::TryCreateConnectionType()
    {
        // Verify we can create a WinRT type we authored
        // Just creating it is enough to know that everything is working.
        winrt::Microsoft::Terminal::TerminalConnection::EchoConnection conn{};
        VERIFY_IS_NOT_NULL(conn);
    }

    void TabTests::TryCreateXamlObjects()
    {
        auto result = RunOnUIThread([]() {
            VERIFY_IS_TRUE(true, L"Congrats! We're running on the UI thread!");

            auto v = winrt::Windows::ApplicationModel::Core::CoreApplication::GetCurrentView();
            VERIFY_IS_NOT_NULL(v, L"Ensure we have a current view");
            // Verify we can create a some XAML objects
            // Just creating all of them is enough to know that everything is working.
            winrt::Windows::UI::Xaml::Controls::UserControl controlRoot;
            VERIFY_IS_NOT_NULL(controlRoot, L"Try making a UserControl");
            winrt::Windows::UI::Xaml::Controls::Grid root;
            VERIFY_IS_NOT_NULL(root, L"Try making a Grid");
            winrt::Windows::UI::Xaml::Controls::SwapChainPanel swapChainPanel;
            VERIFY_IS_NOT_NULL(swapChainPanel, L"Try making a SwapChainPanel");
            winrt::Windows::UI::Xaml::Controls::Primitives::ScrollBar scrollBar;
            VERIFY_IS_NOT_NULL(scrollBar, L"Try making a ScrollBar");
        });

        VERIFY_SUCCEEDED(result);
    }

    void TabTests::CreateSimpleTerminalXamlType()
    {
        winrt::com_ptr<winrt::TerminalApp::implementation::MinMaxCloseControl> mmcc{ nullptr };

        auto result = RunOnUIThread([&mmcc]() {
            mmcc = winrt::make_self<winrt::TerminalApp::implementation::MinMaxCloseControl>();
            VERIFY_IS_NOT_NULL(mmcc);
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::CreateTerminalMuxXamlType()
    {
        winrt::com_ptr<winrt::TerminalApp::implementation::TabRowControl> tabRowControl{ nullptr };

        auto result = RunOnUIThread([&tabRowControl]() {
            tabRowControl = winrt::make_self<winrt::TerminalApp::implementation::TabRowControl>();
            VERIFY_IS_NOT_NULL(tabRowControl);
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::CreateTerminalPage()
    {
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> page{ nullptr };

        _windowProperties = winrt::make_self<winrt::TerminalApp::implementation::WindowProperties>();
        winrt::TerminalApp::WindowProperties props = *_windowProperties;

        _contentManager = winrt::make_self<winrt::TerminalApp::implementation::ContentManager>();
        winrt::TerminalApp::ContentManager contentManager = *_contentManager;

        auto result = RunOnUIThread([&page, props, contentManager]() {
            page = winrt::make_self<winrt::TerminalApp::implementation::TerminalPage>(props, contentManager);
            VERIFY_IS_NOT_NULL(page);
        });
        VERIFY_SUCCEEDED(result);
    }

    // Method Description:
    // - This is a helper to set up a TerminalPage for a unittest. This method
    //   does a couple things:
    //   * Create()'s a TerminalPage with the given settings. Constructing a
    //     TerminalPage so that we can get at its implementation is wacky, so
    //     this helper will do it correctly for you, even if this doesn't make a
    //     ton of sense on the surface. This is also why you need to pass both a
    //     projection and a com_ptr to this method.
    //   * It will use the provided settings object to initialize the TerminalPage
    //   * It will add the TerminalPage to the test Application, so that we can
    //     get actual layout events. Much of the Terminal assumes there's a
    //     non-zero ActualSize to the Terminal window, and adding the Page to
    //     the Application will make it behave as expected.
    //   * It will wait for the TerminalPage to finish initialization before
    //     returning control to the caller. It does this by creating an event and
    //     only setting the event when the TerminalPage raises its Initialized
    //     event, to signal that startup is complete. At this point, there will
    //     be one tab with the default profile in the page.
    //   * It will also ensure that the first tab is focused, since that happens
    //     asynchronously in the application typically.
    // Arguments:
    // - page: a TerminalPage implementation ptr that will receive the new TerminalPage instance
    // - initialSettings: a CascadiaSettings to initialize the TerminalPage with.
    // Return Value:
    // - <none>
    void TabTests::_initializeTerminalPage(winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage>& page,
                                           CascadiaSettings initialSettings)
    {
        // This is super wacky, but we can't just initialize the
        // com_ptr<impl::TerminalPage> in the lambda and assign it back out of
        // the lambda. We'll crash trying to get a weak_ref to the TerminalPage
        // during TerminalPage::Create() below.
        //
        // Instead, create the winrt object, then get a com_ptr to the
        // implementation _from_ the winrt object. This seems to work, even if
        // it's weird.
        winrt::TerminalApp::TerminalPage projectedPage{ nullptr };

        _windowProperties = winrt::make_self<winrt::TerminalApp::implementation::WindowProperties>();
        winrt::TerminalApp::WindowProperties props = *_windowProperties;
        _contentManager = winrt::make_self<winrt::TerminalApp::implementation::ContentManager>();
        winrt::TerminalApp::ContentManager contentManager = *_contentManager;
        Log::Comment(NoThrowString().Format(L"Construct the TerminalPage"));
        auto result = RunOnUIThread([&projectedPage, &page, initialSettings, props, contentManager]() {
            projectedPage = winrt::TerminalApp::TerminalPage(props, contentManager);
            page.copy_from(winrt::get_self<winrt::TerminalApp::implementation::TerminalPage>(projectedPage));
            page->SetSettings(initialSettings, false);
        });
        VERIFY_SUCCEEDED(result);

        VERIFY_IS_NOT_NULL(page);
        VERIFY_IS_NOT_NULL(page->_settings);

        ::details::Event waitForInitEvent;
        if (!waitForInitEvent.IsValid())
        {
            VERIFY_SUCCEEDED(HRESULT_FROM_WIN32(::GetLastError()));
        }
        page->Initialized([&waitForInitEvent](auto&&, auto&&) {
            waitForInitEvent.Set();
        });

        Log::Comment(L"Create() the TerminalPage");

        result = RunOnUIThread([&page]() {
            VERIFY_IS_NOT_NULL(page);
            VERIFY_IS_NOT_NULL(page->_settings);
            page->Create();
            Log::Comment(L"Create()'d the page successfully");

            // Build a NewTab action, to make sure we start with one. The real
            // Terminal will always get one from AppCommandlineArgs.
            NewTerminalArgs newTerminalArgs{};
            NewTabArgs args{ newTerminalArgs };
            ActionAndArgs newTabAction{ ShortcutAction::NewTab, args };
            // push the arg onto the front
            page->_startupActions.push_back(std::move(newTabAction));
            Log::Comment(L"Added a single newTab action");

            auto app = ::winrt::Windows::UI::Xaml::Application::Current();

            winrt::TerminalApp::TerminalPage pp = *page;
            winrt::Windows::UI::Xaml::Window::Current().Content(pp);
            winrt::Windows::UI::Xaml::Window::Current().Activate();
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Wait for the page to finish initializing...");
        VERIFY_SUCCEEDED(waitForInitEvent.Wait());
        Log::Comment(L"...Done");

        result = RunOnUIThread([&page]() {
            // In the real app, this isn't a problem, but doesn't happen
            // reliably in the unit tests.
            Log::Comment(L"Ensure we set the first tab as the selected one.");
            auto tab = page->_tabs.GetAt(0);
            auto tabImpl = page->_GetTabImpl(tab);
            page->_tabView.SelectedItem(tabImpl->TabViewItem());
            page->_UpdatedSelectedTab(tab);
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::TryInitializePage()
    {
        // This is a very simple test to prove we can create settings and a
        // TerminalPage and not only create them successfully, but also create a
        // tab using those settings successfully.

        // - - - IMPORTANT - - -
        // GH#14623: "closeOnExit": "never" is important for all test profiles. Without
        // it, the spawned process exits immediately in the UAP test environment,
        // and the default "automatic" close-on-exit behavior removes the
        // tab/pane asynchronously, racing against test assertions.
        static constexpr std::wstring_view settingsJson0{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "profiles": [
                {
                    "name" : "profile0",
                    "guid": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
                    "historySize": 1,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "historySize": 2,
                    "closeOnExit": "never"
                }
            ]
        })" };

        CascadiaSettings settings0{ settingsJson0, {} };
        VERIFY_IS_NOT_NULL(settings0);

        // This is super wacky, but we can't just initialize the
        // com_ptr<impl::TerminalPage> in the lambda and assign it back out of
        // the lambda. We'll crash trying to get a weak_ref to the TerminalPage
        // during TerminalPage::Create() below.
        //
        // Instead, create the winrt object, then get a com_ptr to the
        // implementation _from_ the winrt object. This seems to work, even if
        // it's weird.
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> page{ nullptr };
        _initializeTerminalPage(page, settings0);

        auto result = RunOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::TryDuplicateBadTab()
    {
        // * Create a tab with a profile with GUID 1
        // * Reload the settings so that GUID 1 is no longer in the list of profiles
        // * Try calling _DuplicateFocusedTab on tab 1
        // * No new tab should be created (and more importantly, the app should not crash)
        //
        // Created to test GH#2455

        static constexpr std::wstring_view settingsJson0{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "profiles": [
                {
                    "name" : "profile0",
                    "guid": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
                    "historySize": 1,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "historySize": 2,
                    "closeOnExit": "never"
                }
            ]
        })" };

        static constexpr std::wstring_view settingsJson1{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "profiles": [
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "historySize": 2,
                    "closeOnExit": "never"
                }
            ]
        })" };

        CascadiaSettings settings0{ settingsJson0, {} };
        VERIFY_IS_NOT_NULL(settings0);

        CascadiaSettings settings1{ settingsJson1, {} };
        VERIFY_IS_NOT_NULL(settings1);

        const auto guid1 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-1111-49a3-80bd-e8fdd045185c}");
        const auto guid2 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-2222-49a3-80bd-e8fdd045185c}");
        const auto guid3 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-3333-49a3-80bd-e8fdd045185c}");

        // This is super wacky, but we can't just initialize the
        // com_ptr<impl::TerminalPage> in the lambda and assign it back out of
        // the lambda. We'll crash trying to get a weak_ref to the TerminalPage
        // during TerminalPage::Create() below.
        //
        // Instead, create the winrt object, then get a com_ptr to the
        // implementation _from_ the winrt object. This seems to work, even if
        // it's weird.
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> page{ nullptr };
        _initializeTerminalPage(page, settings0);

        auto result = RunOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Duplicate the first tab");
        result = RunOnUIThread([&page]() {
            page->_DuplicateFocusedTab();
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(NoThrowString().Format(
            L"Change the settings of the TerminalPage so the first profile is "
            L"no longer in the list of profiles"));
        result = RunOnUIThread([&page, settings1]() {
            page->_settings = settings1;
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Duplicate the tab, and don't crash");
        result = RunOnUIThread([&page]() {
            page->_DuplicateFocusedTab();
            VERIFY_ARE_EQUAL(3u, page->_tabs.Size(), L"We should successfully duplicate a tab hosting a deleted profile.");
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::TryDuplicateBadPane()
    {
        // * Create a tab with a profile with GUID 1
        // * Reload the settings so that GUID 1 is no longer in the list of profiles
        // * Try calling _SplitPane(Duplicate) on tab 1
        // * No new pane should be created (and more importantly, the app should not crash)
        //
        // Created to test GH#2455

        static constexpr std::wstring_view settingsJson0{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "profiles": [
                {
                    "name" : "profile0",
                    "guid": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
                    "historySize": 1,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "historySize": 2,
                    "closeOnExit": "never"
                }
            ]
        })" };

        static constexpr std::wstring_view settingsJson1{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "profiles": [
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "historySize": 2,
                    "closeOnExit": "never"
                }
            ]
        })" };

        CascadiaSettings settings0{ settingsJson0, {} };
        VERIFY_IS_NOT_NULL(settings0);

        CascadiaSettings settings1{ settingsJson1, {} };
        VERIFY_IS_NOT_NULL(settings1);

        const auto guid1 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-1111-49a3-80bd-e8fdd045185c}");
        const auto guid2 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-2222-49a3-80bd-e8fdd045185c}");
        const auto guid3 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-3333-49a3-80bd-e8fdd045185c}");

        // This is super wacky, but we can't just initialize the
        // com_ptr<impl::TerminalPage> in the lambda and assign it back out of
        // the lambda. We'll crash trying to get a weak_ref to the TerminalPage
        // during TerminalPage::Create() below.
        //
        // Instead, create the winrt object, then get a com_ptr to the
        // implementation _from_ the winrt object. This seems to work, even if
        // it's weird.
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> page{ nullptr };
        _initializeTerminalPage(page, settings0);

        auto result = RunOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
        });
        VERIFY_SUCCEEDED(result);

        result = RunOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(1, tab->GetLeafPaneCount());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(NoThrowString().Format(L"Duplicate the first pane"));
        result = RunOnUIThread([&page]() {
            page->_SplitPane(nullptr, SplitDirection::Automatic, 0.5f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));

            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, tab->GetLeafPaneCount());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(NoThrowString().Format(
            L"Change the settings of the TerminalPage so the first profile is "
            L"no longer in the list of profiles"));
        result = RunOnUIThread([&page, settings1]() {
            page->_settings = settings1;
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(NoThrowString().Format(L"Duplicate the pane, and don't crash"));
        result = RunOnUIThread([&page]() {
            page->_SplitPane(nullptr, SplitDirection::Automatic, 0.5f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));

            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(3,
                             tab->GetLeafPaneCount(),
                             L"We should successfully duplicate a pane hosting a deleted profile.");
        });
        VERIFY_SUCCEEDED(result);

        auto cleanup = wil::scope_exit([] {
            auto result = RunOnUIThread([]() {
                // There's something causing us to crash north of
                // TSFInputControl::NotifyEnter, or LayoutRequested. It's very
                // unclear what that issue is. Since these tests don't run in
                // CI, simply log a message so that the dev running these tests
                // knows it's expected.
                Log::Comment(L"This test often crashes on cleanup, even when it succeeds. If it succeeded, then crashes, that's okay.");
            });
            VERIFY_SUCCEEDED(result);
        });
    }

    // Method Description:
    // - This is a helper method for setting up a TerminalPage with some common
    //   settings, and creating the first tab.
    // Arguments:
    // - <none>
    // Return Value:
    // - The initialized TerminalPage, ready to use.
    winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> TabTests::_commonSetup()
    {
        static constexpr std::wstring_view settingsJson0{ LR"(
        {
            "defaultProfile": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
            "showTabsInTitlebar": false,
            "profiles": [
                {
                    "name" : "profile0",
                    "guid": "{6239a42c-1111-49a3-80bd-e8fdd045185c}",
                    "tabTitle" : "Profile 0",
                    "historySize": 1,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile1",
                    "guid": "{6239a42c-2222-49a3-80bd-e8fdd045185c}",
                    "tabTitle" : "Profile 1",
                    "historySize": 2,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile2",
                    "guid": "{6239a42c-3333-49a3-80bd-e8fdd045185c}",
                    "tabTitle" : "Profile 2",
                    "historySize": 3,
                    "closeOnExit": "never"
                },
                {
                    "name" : "profile3",
                    "guid": "{6239a42c-4444-49a3-80bd-e8fdd045185c}",
                    "tabTitle" : "Profile 3",
                    "historySize": 4,
                    "closeOnExit": "never"
                }
            ],
            "schemes":
            [
                {
                    "name": "Campbell",
                    "foreground": "#CCCCCC",
                    "background": "#0C0C0C",
                    "cursorColor": "#FFFFFF",
                    "black": "#0C0C0C",
                    "red": "#C50F1F",
                    "green": "#13A10E",
                    "yellow": "#C19C00",
                    "blue": "#0037DA",
                    "purple": "#881798",
                    "cyan": "#3A96DD",
                    "white": "#CCCCCC",
                    "brightBlack": "#767676",
                    "brightRed": "#E74856",
                    "brightGreen": "#16C60C",
                    "brightYellow": "#F9F1A5",
                    "brightBlue": "#3B78FF",
                    "brightPurple": "#B4009E",
                    "brightCyan": "#61D6D6",
                    "brightWhite": "#F2F2F2"
                },
                {
                    "name": "Vintage",
                    "foreground": "#C0C0C0",
                    "background": "#000000",
                    "cursorColor": "#FFFFFF",
                    "black": "#000000",
                    "red": "#800000",
                    "green": "#008000",
                    "yellow": "#808000",
                    "blue": "#000080",
                    "purple": "#800080",
                    "cyan": "#008080",
                    "white": "#C0C0C0",
                    "brightBlack": "#808080",
                    "brightRed": "#FF0000",
                    "brightGreen": "#00FF00",
                    "brightYellow": "#FFFF00",
                    "brightBlue": "#0000FF",
                    "brightPurple": "#FF00FF",
                    "brightCyan": "#00FFFF",
                    "brightWhite": "#FFFFFF"
                },
                {
                    "name": "One Half Light",
                    "foreground": "#383A42",
                    "background": "#FAFAFA",
                    "cursorColor": "#4F525D",
                    "black": "#383A42",
                    "red": "#E45649",
                    "green": "#50A14F",
                    "yellow": "#C18301",
                    "blue": "#0184BC",
                    "purple": "#A626A4",
                    "cyan": "#0997B3",
                    "white": "#FAFAFA",
                    "brightBlack": "#4F525D",
                    "brightRed": "#DF6C75",
                    "brightGreen": "#98C379",
                    "brightYellow": "#E4C07A",
                    "brightBlue": "#61AFEF",
                    "brightPurple": "#C577DD",
                    "brightCyan": "#56B5C1",
                    "brightWhite": "#FFFFFF"
                }
            ]
        })" };

        CascadiaSettings settings0{ settingsJson0, {} };
        VERIFY_IS_NOT_NULL(settings0);

        const auto guid1 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-1111-49a3-80bd-e8fdd045185c}");
        const auto guid2 = Microsoft::Console::Utils::GuidFromString(L"{6239a42c-2222-49a3-80bd-e8fdd045185c}");

        // This is super wacky, but we can't just initialize the
        // com_ptr<impl::TerminalPage> in the lambda and assign it back out of
        // the lambda. We'll crash trying to get a weak_ref to the TerminalPage
        // during TerminalPage::Create() below.
        //
        // Instead, create the winrt object, then get a com_ptr to the
        // implementation _from_ the winrt object. This seems to work, even if
        // it's weird.
        winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage> page{ nullptr };
        _initializeTerminalPage(page, settings0);

        auto result = RunOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
        });
        VERIFY_SUCCEEDED(result);

        return page;
    }

    void TabTests::TryZoomPane()
    {
        BEGIN_TEST_METHOD_PROPERTIES()
            TEST_METHOD_PROPERTY(L"IsolationLevel", L"Method")
        END_TEST_METHOD_PROPERTIES()

        auto page = _commonSetup();

        Log::Comment(L"Create a second pane");
        auto result = RunOnUIThread([&page]() {
            SplitPaneArgs args{ SplitType::Duplicate };
            ActionEventArgs eventArgs{ args };
            page->_HandleSplitPane(nullptr, eventArgs);
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));

            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Zoom in on the pane");
        result = RunOnUIThread([&page]() {
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Zoom out of the pane");
        result = RunOnUIThread([&page]() {
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::MoveFocusFromZoomedPane()
    {
        auto page = _commonSetup();

        Log::Comment(L"Create a second pane");
        auto result = RunOnUIThread([&page]() {
            // Set up action
            SplitPaneArgs args{ SplitType::Duplicate };
            ActionEventArgs eventArgs{ args };
            page->_HandleSplitPane(nullptr, eventArgs);
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));

            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Zoom in on the pane");
        result = RunOnUIThread([&page]() {
            // Set up action
            ActionEventArgs eventArgs{};

            page->_HandleTogglePaneZoom(nullptr, eventArgs);

            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Move focus. We should still be zoomed.");
        result = RunOnUIThread([&page]() {
            // Set up action
            MoveFocusArgs args{ FocusDirection::Left };
            ActionEventArgs eventArgs{ args };

            page->_HandleMoveFocus(nullptr, eventArgs);

            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::CloseZoomedPane()
    {
        auto page = _commonSetup();

        Log::Comment(L"Create a second pane");
        auto result = RunOnUIThread([&page]() {
            // Set up action
            SplitPaneArgs args{ SplitType::Duplicate };
            ActionEventArgs eventArgs{ args };
            page->_HandleSplitPane(nullptr, eventArgs);
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));

            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Zoom in on the pane");
        result = RunOnUIThread([&page]() {
            // Set up action
            ActionEventArgs eventArgs{};

            page->_HandleTogglePaneZoom(nullptr, eventArgs);

            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(2, firstTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        Log::Comment(L"Close Pane. This should cause us to un-zoom, and remove the second pane from the tree");
        result = RunOnUIThread([&page]() {
            // Set up action
            ActionEventArgs eventArgs{};

            page->_HandleClosePane(nullptr, eventArgs);

            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);

        // Introduce a slight delay to let the events finish propagating
        Sleep(250);

        Log::Comment(L"Check to ensure there's only one pane left.");

        result = RunOnUIThread([&page]() {
            auto firstTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(1, firstTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(firstTab->IsZoomed());
        });
        VERIFY_SUCCEEDED(result);
    }

    void TabTests::SwapPanes()
    {
        auto page = _commonSetup();

        Log::Comment(L"Setup 4 panes.");
        // Create the following layout
        // -------------------
        // |   1    |   2    |
        // |        |        |
        // -------------------
        // |   3    |   4    |
        // |        |        |
        // -------------------
        uint32_t firstId = 0, secondId = 0, thirdId = 0, fourthId = 0;
        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            firstId = tab->_activePane->Id().value();
            // We start with 1 tab, split vertically to get
            // -------------------
            // |   1    |   2    |
            // |        |        |
            // -------------------
            page->_SplitPane(nullptr, SplitDirection::Right, 0.5f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
            secondId = tab->_activePane->Id().value();
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // After this the `2` pane is focused, go back to `1` being focused
            page->_MoveFocus(FocusDirection::Left);
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // Split again to make the 3rd tab
            // -------------------
            // |   1    |        |
            // |        |        |
            // ---------|   2    |
            // |   3    |        |
            // |        |        |
            // -------------------
            page->_SplitPane(nullptr, SplitDirection::Down, 0.5f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            // Split again to make the 3rd tab
            thirdId = tab->_activePane->Id().value();
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // After this the `3` pane is focused, go back to `2` being focused
            page->_MoveFocus(FocusDirection::Right);
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // Split to create the final pane
            // -------------------
            // |   1    |   2    |
            // |        |        |
            // -------------------
            // |   3    |   4    |
            // |        |        |
            // -------------------
            page->_SplitPane(nullptr, SplitDirection::Down, 0.5f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            fourthId = tab->_activePane->Id().value();
        });

        Sleep(250);
        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            // just to be complete, make sure we actually have 4 different ids
            VERIFY_ARE_NOT_EQUAL(firstId, fourthId);
            VERIFY_ARE_NOT_EQUAL(secondId, fourthId);
            VERIFY_ARE_NOT_EQUAL(thirdId, fourthId);
            VERIFY_ARE_NOT_EQUAL(firstId, thirdId);
            VERIFY_ARE_NOT_EQUAL(secondId, thirdId);
            VERIFY_ARE_NOT_EQUAL(firstId, secondId);
        });

        // Gratuitous use of sleep to make sure that the UI has updated properly
        // after each operation.
        Sleep(250);
        // Now try to move the pane through the tree
        Log::Comment(L"Move pane to the left. This should swap panes 3 and 4");
        // -------------------
        // |   1    |   2    |
        // |        |        |
        // -------------------
        // |   4    |   3    |
        // |        |        |
        // -------------------
        TestOnUIThread([&]() {
            // Set up action
            SwapPaneArgs args{ FocusDirection::Left };
            ActionEventArgs eventArgs{ args };

            page->_HandleSwapPane(nullptr, eventArgs);
        });

        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            // Our currently focused pane should be `4`
            VERIFY_ARE_EQUAL(fourthId, tab->_activePane->Id().value());

            // Inspect the tree to make sure we swapped
            VERIFY_ARE_EQUAL(fourthId, tab->_rootPane->_firstChild->_secondChild->Id().value());
            VERIFY_ARE_EQUAL(thirdId, tab->_rootPane->_secondChild->_secondChild->Id().value());
        });

        Sleep(250);

        Log::Comment(L"Move pane to up. This should swap panes 1 and 4");
        // -------------------
        // |   4    |   2    |
        // |        |        |
        // -------------------
        // |   1    |   3    |
        // |        |        |
        // -------------------
        TestOnUIThread([&]() {
            // Set up action
            SwapPaneArgs args{ FocusDirection::Up };
            ActionEventArgs eventArgs{ args };

            page->_HandleSwapPane(nullptr, eventArgs);
        });

        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            // Our currently focused pane should be `4`
            VERIFY_ARE_EQUAL(fourthId, tab->_activePane->Id().value());

            // Inspect the tree to make sure we swapped
            VERIFY_ARE_EQUAL(fourthId, tab->_rootPane->_firstChild->_firstChild->Id().value());
            VERIFY_ARE_EQUAL(firstId, tab->_rootPane->_firstChild->_secondChild->Id().value());
        });

        Sleep(250);

        Log::Comment(L"Move pane to the right. This should swap panes 2 and 4");
        // -------------------
        // |   2    |   4    |
        // |        |        |
        // -------------------
        // |   1    |   3    |
        // |        |        |
        // -------------------
        TestOnUIThread([&]() {
            // Set up action
            SwapPaneArgs args{ FocusDirection::Right };
            ActionEventArgs eventArgs{ args };

            page->_HandleSwapPane(nullptr, eventArgs);
        });

        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            // Our currently focused pane should be `4`
            VERIFY_ARE_EQUAL(fourthId, tab->_activePane->Id().value());

            // Inspect the tree to make sure we swapped
            VERIFY_ARE_EQUAL(fourthId, tab->_rootPane->_secondChild->_firstChild->Id().value());
            VERIFY_ARE_EQUAL(secondId, tab->_rootPane->_firstChild->_firstChild->Id().value());
        });

        Sleep(250);

        Log::Comment(L"Move pane down. This should swap panes 3 and 4");
        // -------------------
        // |   2    |   3    |
        // |        |        |
        // -------------------
        // |   1    |   4    |
        // |        |        |
        // -------------------
        TestOnUIThread([&]() {
            // Set up action
            SwapPaneArgs args{ FocusDirection::Down };
            ActionEventArgs eventArgs{ args };

            page->_HandleSwapPane(nullptr, eventArgs);
        });

        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            // Our currently focused pane should be `4`
            VERIFY_ARE_EQUAL(fourthId, tab->_activePane->Id().value());

            // Inspect the tree to make sure we swapped
            VERIFY_ARE_EQUAL(fourthId, tab->_rootPane->_secondChild->_secondChild->Id().value());
            VERIFY_ARE_EQUAL(thirdId, tab->_rootPane->_secondChild->_firstChild->Id().value());
        });
    }

    // Method Description:
    // - Builds the following layout in the focused tab. Splitting takes the size
    //   of the new pane, so the first child of each split gets 1 - size. The
    //   pane that is focused afterwards is `2`.
    //   ---------------------
    //   |  1  |      2      |   <- vertical split, 30/70
    //   |-------------------|   <- horizontal split, 40/60
    //   |     3     |   4   |   <- vertical split, 70/30
    //   ---------------------
    // Arguments:
    // - page: the page whose first tab has a single pane
    void TabTests::_createNestedSplitTree(winrt::com_ptr<winrt::TerminalApp::implementation::TerminalPage>& page)
    {
        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            // Split `1` to get `1` above the new bottom pane, 40/60.
            page->_SplitPane(nullptr, SplitDirection::Down, 0.6f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // Split the bottom pane into `3` and `4`, 70/30.
            page->_SplitPane(nullptr, SplitDirection::Right, 0.3f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // After this the `4` pane is focused, go up to `1`
            page->_MoveFocus(FocusDirection::Up);
        });
        Sleep(250);
        TestOnUIThread([&]() {
            // Split `1` into `1` and `2`, 30/70.
            page->_SplitPane(nullptr, SplitDirection::Right, 0.7f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            VERIFY_IS_TRUE(SplitRatioIs(tab->_rootPane->_desiredSplitPosition, 0.4f), L"Check the horizontal split");
            VERIFY_IS_TRUE(SplitRatioIs(tab->_rootPane->_firstChild->_desiredSplitPosition, 0.3f), L"Check the top vertical split");
            VERIFY_IS_TRUE(SplitRatioIs(tab->_rootPane->_secondChild->_desiredSplitPosition, 0.7f), L"Check the bottom vertical split");
        });
    }

    void TabTests::MovePaneSubtreeKeepsSplitRatios()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Create a second tab to move panes to");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        TestOnUIThread([&page]() {
            page->_SelectTab(0);
        });
        Sleep(250);

        Log::Comment(L"Focus the parent of the focused pane, so both panes of the top row are moved");
        TestOnUIThread([&page]() {
            VERIFY_IS_TRUE(page->_MoveFocus(FocusDirection::Parent));

            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_IS_TRUE(tab->_activePane == tab->_rootPane->_firstChild);
        });
        Sleep(250);

        Log::Comment(L"Move the top row to the second tab");
        TestOnUIThread([&page]() {
            MovePaneArgs args{ 1u, L"" };
            VERIFY_IS_TRUE(page->_MovePane(args));
        });
        Sleep(250);

        TestOnUIThread([&page]() {
            auto sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            auto targetTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_ARE_EQUAL(2, sourceTab->GetLeafPaneCount());
            VERIFY_ARE_EQUAL(3, targetTab->GetLeafPaneCount());

            Log::Comment(L"The bottom row takes the place of the root, and keeps its ratio");
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_desiredSplitPosition, 0.7f));

            Log::Comment(L"The split at the attach point is new, the moved row keeps its ratio");
            VERIFY_IS_TRUE(SplitRatioIs(targetTab->_rootPane->_desiredSplitPosition, 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(targetTab->_rootPane->_secondChild->_desiredSplitPosition, 0.3f));
        });
    }

    void TabTests::MovePaneWholeTreeKeepsSplitRatios()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Create a second tab to move panes to");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        // Moving the root closes the first tab, so hold on to the second one.
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> targetTab;
        TestOnUIThread([&]() {
            targetTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            page->_SelectTab(0);
        });
        Sleep(250);

        Log::Comment(L"Focus the root pane of the first tab, so all of its panes are moved");
        TestOnUIThread([&page]() {
            VERIFY_IS_TRUE(page->_MoveFocus(FocusDirection::Parent));
        });
        Sleep(250);
        TestOnUIThread([&page]() {
            VERIFY_IS_TRUE(page->_MoveFocus(FocusDirection::Parent));

            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_IS_TRUE(tab->_activePane == tab->_rootPane);
        });
        Sleep(250);

        Log::Comment(L"Move the whole tree to the second tab");
        TestOnUIThread([&page]() {
            MovePaneArgs args{ 1u, L"" };
            VERIFY_IS_TRUE(page->_MovePane(args));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(5, targetTab->GetLeafPaneCount());

            Log::Comment(L"The split at the attach point is new, every split of the moved tree keeps its ratio");
            const auto& root{ targetTab->_rootPane };
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_secondChild->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_secondChild->_firstChild->_desiredSplitPosition, 0.3f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_secondChild->_secondChild->_desiredSplitPosition, 0.7f));
        });
    }

    void TabTests::BuildStartupActionsKeepsSplitRatios()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        TestOnUIThread([&page]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));

            // splitPane actions in the order that they are replayed. Each
            // splits the focused pane, which is the pane that holds the space
            // of the subtree that the action belongs to, and its size is the
            // size of the new pane.
            const auto collectSplits = [](const std::vector<ActionAndArgs>& actions) {
                std::vector<SplitPaneArgs> splits;
                for (const auto& action : actions)
                {
                    if (const auto splitArgs{ action.Args().try_as<SplitPaneArgs>() })
                    {
                        splits.push_back(splitArgs);
                    }
                }
                return splits;
            };

            Log::Comment(L"Serialize the tab the way moving it to another window does");
            const auto tabSplits = collectSplits(tab->_rootPane->BuildStartupActions(0, 1, BuildStartupKind::Content).args);
            VERIFY_IS_TRUE(tabSplits.size() == 3, L"One split for each split of the tree");

            // The root split creates `3`. Then `2` is split off of `1` inside
            // of `1`'s space, and `4` off of `3` inside of `3`'s space.
            VERIFY_IS_TRUE(tabSplits[0].SplitDirection() == SplitDirection::Down);
            VERIFY_IS_TRUE(SplitRatioIs(tabSplits[0].SplitSize(), 0.6f));
            VERIFY_IS_TRUE(tabSplits[1].SplitDirection() == SplitDirection::Right);
            VERIFY_IS_TRUE(SplitRatioIs(tabSplits[1].SplitSize(), 0.7f));
            VERIFY_IS_TRUE(tabSplits[2].SplitDirection() == SplitDirection::Right);
            VERIFY_IS_TRUE(SplitRatioIs(tabSplits[2].SplitSize(), 0.3f));

            Log::Comment(L"Serialize the whole tree the way moving a pane to another window does");
            const auto paneSplits = collectSplits(tab->_rootPane->BuildStartupActions(0, 1, BuildStartupKind::MovePane).args);
            VERIFY_IS_TRUE(paneSplits.size() == 4, L"The first pane is split off of the pane that receives the tree");

            VERIFY_IS_TRUE(SplitRatioIs(paneSplits[0].SplitSize(), 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(paneSplits[1].SplitSize(), 0.6f));
            VERIFY_IS_TRUE(SplitRatioIs(paneSplits[2].SplitSize(), 0.7f));
            VERIFY_IS_TRUE(SplitRatioIs(paneSplits[3].SplitSize(), 0.3f));
        });
    }

    void TabTests::SplitterDragResizesSplit()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        TestOnUIThread([&page]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            const auto& root{ tab->_rootPane };

            Log::Comment(L"Drag the horizontal splitter to a quarter of a pane that is 1000 DIPs tall");
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(250.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.25f));

            Log::Comment(L"The grid definitions follow the new ratio");
            VERIFY_ARE_EQUAL(2u, root->_root.RowDefinitions().Size());
            VERIFY_IS_TRUE(std::abs(root->_root.RowDefinitions().GetAt(0).Height().Value - 25.0) < 0.1);
            VERIFY_IS_TRUE(std::abs(root->_root.RowDefinitions().GetAt(1).Height().Value - 75.0) < 0.1);

            Log::Comment(L"Drag it again, from the other direction");
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(800.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.8f));

            Log::Comment(L"A vertical splitter uses the position along its own direction");
            const auto& topRow{ root->_firstChild };
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(600.f, 1200.f));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.5f));
            VERIFY_ARE_EQUAL(2u, topRow->_root.ColumnDefinitions().Size());
            VERIFY_IS_TRUE(std::abs(topRow->_root.ColumnDefinitions().GetAt(0).Width().Value - 50.0) < 0.1);

            Log::Comment(L"Leaves and panes without a size can't be resized");
            VERIFY_IS_FALSE(topRow->_firstChild->_ResizeFromSplitterDrag(10.f, 100.f));
            VERIFY_IS_FALSE(root->_ResizeFromSplitterDrag(10.f, 0.f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.8f));
        });
    }

    void TabTests::SplitterDragClampsToMinimumSize()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        TestOnUIThread([&page]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            const auto& root{ tab->_rootPane };
            const auto& topRow{ root->_firstChild };
            constexpr auto total = 1000.f;

            Log::Comment(L"Dragging a horizontal splitter beyond either end keeps the minimum height of the children");
            const auto firstMinHeight = root->_firstChild->_GetMinSize().Height;
            const auto secondMinHeight = root->_secondChild->_GetMinSize().Height;
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(-50.f, total));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, firstMinHeight / total));
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(total + 50.f, total));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 1.f - secondMinHeight / total));

            Log::Comment(L"Dragging a vertical splitter beyond either end keeps the minimum width of the children");
            const auto firstMinWidth = topRow->_firstChild->_GetMinSize().Width;
            const auto secondMinWidth = topRow->_secondChild->_GetMinSize().Width;
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(-50.f, total));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, firstMinWidth / total));
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(total + 50.f, total));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 1.f - secondMinWidth / total));

            Log::Comment(L"A position inside of the allowed range is used as it is");
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(500.f, total));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.5f));
        });
    }

    void TabTests::SplitterDragOnlyResizesOwningSplit()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        TestOnUIThread([&page]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            const auto& root{ tab->_rootPane };
            const auto& topRow{ root->_firstChild };
            const auto& bottomRow{ root->_secondChild };

            Log::Comment(L"Drag the splitter of the top row");
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(500.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f), L"The horizontal split didn't change");
            VERIFY_IS_TRUE(SplitRatioIs(bottomRow->_desiredSplitPosition, 0.7f), L"The bottom row didn't change");

            Log::Comment(L"Drag the splitter of the bottom row");
            VERIFY_IS_TRUE(bottomRow->_ResizeFromSplitterDrag(900.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(bottomRow->_desiredSplitPosition, 0.9f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f), L"The horizontal split didn't change");
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.5f), L"The top row didn't change");

            Log::Comment(L"Drag the splitter of the root");
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(700.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.7f));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.5f), L"The top row didn't change");
            VERIFY_IS_TRUE(SplitRatioIs(bottomRow->_desiredSplitPosition, 0.9f), L"The bottom row didn't change");

            Log::Comment(L"The new ratios are what gets serialized for the layout");
            const auto actions = root->BuildStartupActions(0, 1, BuildStartupKind::Content).args;
            std::vector<SplitPaneArgs> splits;
            for (const auto& action : actions)
            {
                if (const auto splitArgs{ action.Args().try_as<SplitPaneArgs>() })
                {
                    splits.push_back(splitArgs);
                }
            }
            VERIFY_IS_TRUE(splits.size() == 3);
            VERIFY_IS_TRUE(SplitRatioIs(splits[0].SplitSize(), 0.3f));
            VERIFY_IS_TRUE(SplitRatioIs(splits[1].SplitSize(), 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(splits[2].SplitSize(), 0.1f));
        });
    }

    void TabTests::SplitterDragCancelRestoresSplit()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        TestOnUIThread([&page]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            const auto& root{ tab->_rootPane };
            const auto& topRow{ root->_firstChild };

            Log::Comment(L"Without a drag in progress, there's nothing to cancel");
            VERIFY_IS_FALSE(root->_CancelSplitterDrag());
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f));

            Log::Comment(L"Drag the horizontal splitter away from where it was, then cancel");
            root->_BeginSplitterDrag(1, {});
            VERIFY_IS_TRUE(root->_splitterDragPointerId.has_value());
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(800.f, 1000.f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.8f));
            VERIFY_IS_TRUE(root->_CancelSplitterDrag());

            Log::Comment(L"The split is back where it was when the drag began, and the drag is over");
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f));
            VERIFY_IS_FALSE(root->_splitterDragPointerId.has_value());
            VERIFY_ARE_EQUAL(2u, root->_root.RowDefinitions().Size());
            VERIFY_IS_TRUE(std::abs(root->_root.RowDefinitions().GetAt(0).Height().Value - 40.0) < 0.1);
            VERIFY_IS_TRUE(std::abs(root->_root.RowDefinitions().GetAt(1).Height().Value - 60.0) < 0.1);

            Log::Comment(L"A second cancel does nothing");
            VERIFY_IS_FALSE(root->_CancelSplitterDrag());
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f));

            Log::Comment(L"The next drag can be started and cancelled again");
            root->_BeginSplitterDrag(1, {});
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(250.f, 1000.f));
            VERIFY_IS_TRUE(root->_CancelSplitterDrag());
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f));

            Log::Comment(L"Cancelling a drag only touches the split that was dragged");
            root->_BeginSplitterDrag(1, {});
            VERIFY_IS_TRUE(root->_ResizeFromSplitterDrag(300.f, 1000.f));
            VERIFY_IS_TRUE(topRow->_ResizeFromSplitterDrag(900.f, 1000.f));
            VERIFY_IS_TRUE(root->_CancelSplitterDrag());
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.9f));
        });
    }

    void TabTests::SplitterFollowsPaneTreeChanges()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits");
        _createNestedSplitTree(page);

        // Every split pane has one splitter on top of its two children, in the
        // cell of the second child and in the direction of its split. Leaves
        // have none, only their content and maybe their grab handle (see
        // PaneDragHandleFollowsPaneTreeChanges).
        const auto verifySplitters = [](const std::shared_ptr<Pane>& root) {
            root->WalkTree([](const auto& pane) {
                const auto children{ pane->_root.Children() };
                if (pane->_IsLeaf())
                {
                    uint32_t index{ 0 };
                    const auto hasDragHandle{ pane->_dragHandle && children.IndexOf(pane->_dragHandle, index) };
                    VERIFY_ARE_EQUAL(hasDragHandle ? 2u : 1u, children.Size());
                    return;
                }

                VERIFY_ARE_EQUAL(3u, children.Size());
                VERIFY_IS_TRUE(static_cast<bool>(pane->_splitter));
                uint32_t index{ 0 };
                VERIFY_IS_TRUE(children.IndexOf(pane->_splitter, index));
                VERIFY_ARE_EQUAL(2u, index);
                if (pane->_splitState == SplitState::Vertical)
                {
                    VERIFY_ARE_EQUAL(1, Grid::GetColumn(pane->_splitter));
                    VERIFY_ARE_EQUAL(0, Grid::GetRow(pane->_splitter));
                }
                else
                {
                    VERIFY_ARE_EQUAL(0, Grid::GetColumn(pane->_splitter));
                    VERIFY_ARE_EQUAL(1, Grid::GetRow(pane->_splitter));
                }
            });
        };

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            Log::Comment(L"After splitting");
            verifySplitters(tab->_rootPane);

            Log::Comment(L"Toggle the orientation of the split that holds the focused pane");
            VERIFY_IS_TRUE(tab->_rootPane->ToggleSplitOrientation());
            VERIFY_IS_TRUE(tab->_rootPane->_firstChild->_splitState == SplitState::Horizontal);
            verifySplitters(tab->_rootPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));

            Log::Comment(L"Zoom the focused pane. Its parent doesn't show its children, or its splitter");
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            VERIFY_IS_TRUE(tab->IsZoomed());
            VERIFY_ARE_EQUAL(0u, tab->_rootPane->_firstChild->_root.Children().Size());
            VERIFY_ARE_EQUAL(3u, tab->_rootPane->_root.Children().Size());
        });
        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));

            Log::Comment(L"Unzoom, which brings the splitter back");
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            VERIFY_IS_FALSE(tab->IsZoomed());
            verifySplitters(tab->_rootPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"Close the focused pane, which turns its parent into a leaf");
            ActionEventArgs eventArgs{};
            page->_HandleClosePane(nullptr, eventArgs);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            VERIFY_ARE_EQUAL(3, tab->GetLeafPaneCount());
            VERIFY_IS_TRUE(tab->_rootPane->_firstChild->_IsLeaf());
            verifySplitters(tab->_rootPane);
        });
    }

    // Method Description:
    // - Merges the first tab, with the panes of _createNestedSplitTree, into a
    //   second tab that is split like this, with `b` focused:
    //   ---------
    //   |   a   |   <- horizontal split, 70/30
    //   |-------|
    //   |   b   |
    //   ---------
    //   Then checks where the panes of the first tab end up.
    // Arguments:
    // - where: where the panes of the first tab go in the second tab
    void TabTests::_mergeTabAndVerify(const PaneAttachTarget& where)
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Create a second tab with two panes to merge the first one into");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        TestOnUIThread([&page]() {
            page->_SelectTab(1);
        });
        Sleep(250);

        TestOnUIThread([&page]() {
            page->_SplitPane(nullptr, SplitDirection::Down, 0.3f, page->_MakePane(nullptr, page->_GetFocusedTab(), nullptr));
        });
        Sleep(250);

        Log::Comment(L"Select the first tab, like when it's dragged");
        TestOnUIThread([&page]() {
            page->_SelectTab(0);
        });
        Sleep(250);

        // Merging closes the first tab, so hold on to both tabs, and to the
        // panes of the first one.
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> sourceTab;
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> targetTab;
        std::shared_ptr<Pane> sourceRoot;
        std::shared_ptr<Pane> sourceFocus;
        TestOnUIThread([&]() {
            sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            targetTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_ARE_EQUAL(2, targetTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(SplitRatioIs(targetTab->_rootPane->_desiredSplitPosition, 0.7f));
            sourceRoot = sourceTab->_rootPane;
            sourceFocus = sourceTab->_activePane;

            Log::Comment(L"A tab can't be merged into itself");
            VERIFY_IS_FALSE(page->_MergeTab(sourceTab, sourceTab, where));
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

            Log::Comment(L"Merge the first tab into the second one");
            VERIFY_IS_TRUE(page->_MergeTab(sourceTab, targetTab, where));

            Log::Comment(L"The pane that was focused in the first tab is focused");
            VERIFY_IS_TRUE(targetTab->_activePane == sourceFocus);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"The first tab is closed, and the second one is shown with all of the panes");
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            VERIFY_IS_TRUE(page->_GetFocusedTabImpl() == targetTab);
            VERIFY_ARE_EQUAL(6, targetTab->GetLeafPaneCount());

            const auto& root{ targetTab->_rootPane };
            if (where.atRoot)
            {
                Log::Comment(L"The moved panes are in a new 50/50 split next to all of the panes of the second tab");
                const auto movedFirst = where.direction == SplitDirection::Left || where.direction == SplitDirection::Up;
                const auto vertical = where.direction == SplitDirection::Left || where.direction == SplitDirection::Right;
                VERIFY_IS_TRUE((movedFirst ? root->_firstChild : root->_secondChild) == sourceRoot);
                VERIFY_IS_TRUE(root->_splitState == (vertical ? SplitState::Vertical : SplitState::Horizontal));
                VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.5f));

                Log::Comment(L"The split of the second tab keeps its ratio");
                const auto& kept{ movedFirst ? root->_secondChild : root->_firstChild };
                VERIFY_IS_TRUE(kept->_splitState == SplitState::Horizontal);
                VERIFY_IS_TRUE(SplitRatioIs(kept->_desiredSplitPosition, 0.7f));
            }
            else
            {
                Log::Comment(L"The moved panes are in a new 50/50 split of the focused pane of the second tab");
                VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.7f));
                VERIFY_IS_TRUE(root->_secondChild->_secondChild == sourceRoot);
                VERIFY_IS_TRUE(SplitRatioIs(root->_secondChild->_desiredSplitPosition, 0.5f));
            }

            Log::Comment(L"Every split of the moved panes keeps its ratio");
            VERIFY_IS_TRUE(SplitRatioIs(sourceRoot->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(sourceRoot->_firstChild->_desiredSplitPosition, 0.3f));
            VERIFY_IS_TRUE(SplitRatioIs(sourceRoot->_secondChild->_desiredSplitPosition, 0.7f));
        });
    }

    void TabTests::MergeTabIntoActivePane()
    {
        _mergeTabAndVerify({ SplitDirection::Automatic, false });
    }

    void TabTests::MergeTabAtRootLeft()
    {
        _mergeTabAndVerify({ SplitDirection::Left, true });
    }

    void TabTests::MergeTabAtRootRight()
    {
        _mergeTabAndVerify({ SplitDirection::Right, true });
    }

    void TabTests::MergeTabAtRootUp()
    {
        _mergeTabAndVerify({ SplitDirection::Up, true });
    }

    void TabTests::MergeTabAtRootDown()
    {
        _mergeTabAndVerify({ SplitDirection::Down, true });
    }

    void TabTests::PaneDropZones()
    {
        using Page = winrt::TerminalApp::implementation::TerminalPage;
        const winrt::Windows::Foundation::Size size{ 1000, 500 };
        const auto zone = [&](const float x, const float y) {
            return Page::_PaneAttachTargetFromPoint({ x, y }, size);
        };
        const PaneAttachTarget center{};

        Log::Comment(L"The middle of the content splits the active pane");
        VERIFY_IS_TRUE((zone(500.f, 250.f) == center));
        VERIFY_IS_TRUE((zone(300.f, 250.f) == center));
        VERIFY_IS_TRUE((zone(250.f, 250.f) == center));

        Log::Comment(L"The outer quarter at each edge splits around all of the panes");
        VERIFY_IS_TRUE((zone(249.f, 250.f) == PaneAttachTarget{ SplitDirection::Left, true }));
        VERIFY_IS_TRUE((zone(50.f, 250.f) == PaneAttachTarget{ SplitDirection::Left, true }));
        VERIFY_IS_TRUE((zone(950.f, 250.f) == PaneAttachTarget{ SplitDirection::Right, true }));
        VERIFY_IS_TRUE((zone(500.f, 25.f) == PaneAttachTarget{ SplitDirection::Up, true }));
        VERIFY_IS_TRUE((zone(500.f, 475.f) == PaneAttachTarget{ SplitDirection::Down, true }));

        Log::Comment(L"In a corner, the closest edge wins, relative to the size of the content");
        VERIFY_IS_TRUE((zone(25.f, 50.f) == PaneAttachTarget{ SplitDirection::Left, true }));
        VERIFY_IS_TRUE((zone(50.f, 15.f) == PaneAttachTarget{ SplitDirection::Up, true }));
        VERIFY_IS_TRUE((zone(990.f, 480.f) == PaneAttachTarget{ SplitDirection::Right, true }));
        VERIFY_IS_TRUE((zone(950.f, 490.f) == PaneAttachTarget{ SplitDirection::Down, true }));

        Log::Comment(L"Points outside of the content count as being on its edge");
        VERIFY_IS_TRUE((zone(-10.f, 250.f) == PaneAttachTarget{ SplitDirection::Left, true }));
        VERIFY_IS_TRUE((zone(500.f, 600.f) == PaneAttachTarget{ SplitDirection::Down, true }));

        Log::Comment(L"Content without a size splits the active pane");
        VERIFY_IS_TRUE((Page::_PaneAttachTargetFromPoint({ 10.f, 10.f }, { 0.f, 0.f }) == center));
    }

    void TabTests::HeaderMergeZone()
    {
        using Page = winrt::TerminalApp::implementation::TerminalPage;

        Log::Comment(L"The middle half of a tab header merges the tabs");
        VERIFY_IS_TRUE(Page::_IsInHeaderMergeZone(25, 100));
        VERIFY_IS_TRUE(Page::_IsInHeaderMergeZone(50, 100));
        VERIFY_IS_TRUE(Page::_IsInHeaderMergeZone(75, 100));

        Log::Comment(L"The outer quarters are left to the TabView, to reorder the tabs");
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(0, 100));
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(20, 100));
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(80, 100));
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(100, 100));

        Log::Comment(L"A header without a size doesn't merge anything");
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(0, 0));
        VERIFY_IS_FALSE(Page::_IsInHeaderMergeZone(10, 0));
    }

    // Method Description:
    // - Returns whether the given pane shows the grab handle that drags it
    //   around, on top of its content.
    bool TabTests::_hasDragHandle(const std::shared_ptr<Pane>& pane)
    {
        uint32_t index{ 0 };
        return pane->_dragHandle && pane->_root.Children().IndexOf(pane->_dragHandle, index);
    }

    void TabTests::MovePaneToNewTabAtIndex()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Create a second tab, to put the new tab in front of");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> sourceTab;
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> otherTab;
        TestOnUIThread([&]() {
            sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            otherTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            page->_SelectTab(0);
        });
        Sleep(250);

        std::shared_ptr<Pane> movedPane;
        TestOnUIThread([&]() {
            Log::Comment(L"The only pane of a tab already is a tab of its own, so it isn't moved");
            VERIFY_IS_FALSE(page->_MovePaneToNewTab(otherTab, otherTab->_rootPane, 1));
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

            Log::Comment(L"Move the pane in the bottom right corner, which isn't the focused one, to a new tab between the two tabs");
            movedPane = sourceTab->_rootPane->_secondChild->_secondChild;
            VERIFY_IS_TRUE(movedPane->_IsLeaf());
            VERIFY_IS_FALSE(sourceTab->_activePane == movedPane);
            VERIFY_IS_TRUE(page->_MovePaneToNewTab(sourceTab, movedPane, 1));

            Log::Comment(L"The new tab has the moved pane, and it's focused");
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_IS_TRUE(newTab->_rootPane == movedPane);
            VERIFY_IS_TRUE(newTab->_activePane == movedPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"The new tab is in between the other two, and it's shown");
            VERIFY_ARE_EQUAL(3u, page->_tabs.Size());
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_IS_TRUE(page->_GetTabImpl(page->_tabs.GetAt(0)) == sourceTab);
            VERIFY_IS_TRUE(page->_GetTabImpl(page->_tabs.GetAt(2)) == otherTab);
            VERIFY_IS_TRUE(page->_GetFocusedTabImpl() == newTab);
            VERIFY_ARE_EQUAL(1, newTab->GetLeafPaneCount());
            VERIFY_IS_FALSE(_hasDragHandle(movedPane), L"A pane without siblings has no grab handle");

            Log::Comment(L"The pane next to the moved one takes its place, the other splits keep their ratios");
            VERIFY_ARE_EQUAL(3, sourceTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(sourceTab->_rootPane->_secondChild->_IsLeaf());
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_firstChild->_desiredSplitPosition, 0.3f));
        });
    }

    void TabTests::MovePaneSubtreeToNewTab()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Focus the parent of the focused pane, so both panes of the top row are moved");
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> sourceTab;
        std::shared_ptr<Pane> movedPane;
        TestOnUIThread([&]() {
            VERIFY_IS_TRUE(page->_MoveFocus(FocusDirection::Parent));

            sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            movedPane = sourceTab->_rootPane->_firstChild;
            VERIFY_IS_TRUE(sourceTab->_activePane == movedPane);
        });
        Sleep(250);

        Log::Comment(L"Move the top row to a new tab, like the Terminal.MovePaneToNewTab command does");
        TestOnUIThread([&]() {
            MovePaneArgs args{ UINT32_MAX, L"" };
            VERIFY_IS_TRUE(page->_MovePane(args));

            Log::Comment(L"The new tab has the top row, which stays focused");
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_IS_TRUE(newTab->_rootPane == movedPane);
            VERIFY_IS_TRUE(newTab->_activePane == movedPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
            VERIFY_IS_TRUE(page->_GetTabImpl(page->_tabs.GetAt(0)) == sourceTab);
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_IS_TRUE(page->_GetFocusedTabImpl() == newTab);

            Log::Comment(L"The moved row keeps its split and its ratio");
            VERIFY_ARE_EQUAL(2, newTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(newTab->_rootPane->_splitState == SplitState::Vertical);
            VERIFY_IS_TRUE(SplitRatioIs(newTab->_rootPane->_desiredSplitPosition, 0.3f));

            Log::Comment(L"The bottom row takes the place of the root, and keeps its ratio");
            VERIFY_ARE_EQUAL(2, sourceTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(sourceTab->_rootPane->_splitState == SplitState::Vertical);
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_desiredSplitPosition, 0.7f));
        });

        Log::Comment(L"Moving all of the panes of a tab to a new tab does nothing");
        TestOnUIThread([&]() {
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            // Once the new tab is shown, one of its panes gets the focus.
            // Go back up to the root, which has all of the panes.
            if (newTab->_activePane != newTab->_rootPane)
            {
                VERIFY_IS_TRUE(page->_MoveFocus(FocusDirection::Parent));
            }
            VERIFY_IS_TRUE(newTab->_activePane == newTab->_rootPane);

            MovePaneArgs args{ UINT32_MAX, L"" };
            VERIFY_IS_FALSE(page->_MovePane(args));
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
            VERIFY_ARE_EQUAL(2, newTab->GetLeafPaneCount());
        });
    }

    void TabTests::MovePaneToOtherTab()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        Log::Comment(L"Create a second tab to move panes to");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> sourceTab;
        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> targetTab;
        TestOnUIThread([&]() {
            sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            targetTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            page->_SelectTab(0);
        });
        Sleep(250);

        std::shared_ptr<Pane> movedPane;
        TestOnUIThread([&]() {
            movedPane = sourceTab->_rootPane->_secondChild->_secondChild;

            Log::Comment(L"A pane can't be moved into its own tab this way");
            VERIFY_IS_FALSE(page->_MovePaneToTab(sourceTab, movedPane, sourceTab, PaneAttachTarget{}));
            VERIFY_ARE_EQUAL(4, sourceTab->GetLeafPaneCount());

            Log::Comment(L"Move the pane in the bottom right corner, which isn't the focused one, into the second tab");
            VERIFY_IS_TRUE(page->_MovePaneToTab(sourceTab, movedPane, targetTab, PaneAttachTarget{}));

            Log::Comment(L"The moved pane is focused");
            VERIFY_IS_TRUE(targetTab->_activePane == movedPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"Both tabs are still there, and the second one is shown");
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
            VERIFY_IS_TRUE(page->_GetFocusedTabImpl() == targetTab);

            Log::Comment(L"The moved pane is in a new 50/50 split of the focused pane of the second tab");
            VERIFY_ARE_EQUAL(2, targetTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(targetTab->_rootPane->_secondChild == movedPane);
            VERIFY_IS_TRUE(SplitRatioIs(targetTab->_rootPane->_desiredSplitPosition, 0.5f));

            Log::Comment(L"The pane next to the moved one takes its place, the other splits keep their ratios");
            VERIFY_ARE_EQUAL(3, sourceTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(sourceTab->_rootPane->_secondChild->_IsLeaf());
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(sourceTab->_rootPane->_firstChild->_desiredSplitPosition, 0.3f));
        });

        // Moving all of the panes of the second tab closes it, so hold on to
        // its root pane.
        std::shared_ptr<Pane> targetRoot;
        TestOnUIThread([&]() {
            Log::Comment(L"Moving all of the panes of a tab into another tab merges the two tabs");
            targetRoot = targetTab->_rootPane;
            VERIFY_IS_TRUE(page->_MovePaneToTab(targetTab, targetRoot, sourceTab, PaneAttachTarget{ SplitDirection::Right, true }));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            VERIFY_IS_TRUE(page->_GetFocusedTabImpl() == sourceTab);
            VERIFY_ARE_EQUAL(5, sourceTab->GetLeafPaneCount());

            Log::Comment(L"The panes of the second tab are in a new 50/50 split next to all of the panes of the first tab");
            const auto& root{ sourceTab->_rootPane };
            VERIFY_IS_TRUE(root->_secondChild == targetRoot);
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.5f));
            VERIFY_IS_TRUE(SplitRatioIs(root->_firstChild->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(SplitRatioIs(targetRoot->_desiredSplitPosition, 0.5f));
        });
    }

    // Method Description:
    // - Moves the pane in the bottom right corner of the panes of
    //   _createNestedSplitTree to an edge of its own tab, like dropping it
    //   there after dragging it by its grab handle does, and checks where it
    //   ends up.
    // Arguments:
    // - direction: the edge to move the pane to
    void TabTests::_movePaneToEdgeAndVerify(const SplitDirection direction)
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create nested splits with non-default ratios");
        _createNestedSplitTree(page);

        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> tab;
        std::shared_ptr<Pane> root;
        std::shared_ptr<Pane> topRow;
        std::shared_ptr<Pane> movedPane;
        TestOnUIThread([&]() {
            tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            root = tab->_rootPane;
            topRow = root->_firstChild;
            movedPane = root->_secondChild->_secondChild;
            const PaneAttachTarget edge{ direction, true };

            Log::Comment(L"Dropping a pane onto the middle of its own tab doesn't move it");
            VERIFY_IS_FALSE(static_cast<bool>(page->_PaneDragContentTarget(tab, movedPane, PaneAttachTarget{})));
            VERIFY_IS_FALSE(page->_MovePaneToEdge(tab, movedPane, SplitDirection::Automatic));

            Log::Comment(L"All of the panes of a tab can't go next to themselves");
            VERIFY_IS_FALSE(static_cast<bool>(page->_PaneDragContentTarget(tab, root, edge)));
            VERIFY_IS_FALSE(page->_MovePaneToEdge(tab, root, direction));
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());

            Log::Comment(L"Dropping a pane onto an edge of its own tab moves it there, and focuses it");
            VERIFY_IS_TRUE(page->_PaneDragContentTarget(tab, movedPane, edge) == tab);
            VERIFY_IS_TRUE(page->_MovePaneToEdge(tab, movedPane, direction));
            VERIFY_IS_TRUE(tab->_activePane == movedPane);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"The tab still has all of its panes, and is the only tab");
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            VERIFY_ARE_EQUAL(4, tab->GetLeafPaneCount());
            VERIFY_IS_TRUE(tab->_rootPane == root);

            Log::Comment(L"The moved pane is in a new 50/50 split next to all of the other panes");
            const auto movedFirst = direction == SplitDirection::Left || direction == SplitDirection::Up;
            const auto vertical = direction == SplitDirection::Left || direction == SplitDirection::Right;
            VERIFY_IS_TRUE((movedFirst ? root->_firstChild : root->_secondChild) == movedPane);
            VERIFY_IS_TRUE(root->_splitState == (vertical ? SplitState::Vertical : SplitState::Horizontal));
            VERIFY_IS_TRUE(SplitRatioIs(root->_desiredSplitPosition, 0.5f));

            Log::Comment(L"The other panes keep their splits and ratios, and the pane next to the moved one takes its place");
            const auto& kept{ movedFirst ? root->_secondChild : root->_firstChild };
            VERIFY_IS_TRUE(kept->_splitState == SplitState::Horizontal);
            VERIFY_IS_TRUE(SplitRatioIs(kept->_desiredSplitPosition, 0.4f));
            VERIFY_IS_TRUE(kept->_firstChild == topRow);
            VERIFY_IS_TRUE(SplitRatioIs(topRow->_desiredSplitPosition, 0.3f));
            VERIFY_IS_TRUE(kept->_secondChild->_IsLeaf());
        });
    }

    void TabTests::MovePaneToEdgeLeft()
    {
        _movePaneToEdgeAndVerify(SplitDirection::Left);
    }

    void TabTests::MovePaneToEdgeRight()
    {
        _movePaneToEdgeAndVerify(SplitDirection::Right);
    }

    void TabTests::MovePaneToEdgeUp()
    {
        _movePaneToEdgeAndVerify(SplitDirection::Up);
    }

    void TabTests::MovePaneToEdgeDown()
    {
        _movePaneToEdgeAndVerify(SplitDirection::Down);
    }

    void TabTests::PaneDragHandleFollowsPaneTreeChanges()
    {
        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        // Exactly the leaves with siblings have a grab handle, unless panes
        // can't be dragged around at all.
        const auto verifyDragHandles = [](const std::shared_ptr<Pane>& root, const bool enabled) {
            root->WalkTree([&](const auto& pane) {
                VERIFY_ARE_EQUAL(enabled && pane->_IsLeaf() && pane != root, _hasDragHandle(pane));
            });
        };

        TestOnUIThread([&]() {
            Log::Comment(L"The only pane of a tab has no siblings to be dragged between");
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            verifyDragHandles(tab->_rootPane, true);
            VERIFY_IS_FALSE(_hasDragHandle(tab->_rootPane));
        });

        Log::Comment(L"Create nested splits");
        _createNestedSplitTree(page);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));
            Log::Comment(L"After splitting");
            verifyDragHandles(tab->_rootPane, true);

            Log::Comment(L"Turn off dragging tabs around, which turns off dragging panes around as well");
            page->_settings.GlobalSettings().EnableTabDragDrop(false);
            page->_updateThemeColors();
            verifyDragHandles(tab->_rootPane, false);

            Log::Comment(L"Turn it back on");
            page->_settings.GlobalSettings().EnableTabDragDrop(true);
            page->_updateThemeColors();
            verifyDragHandles(tab->_rootPane, true);
        });
        Sleep(250);

        std::shared_ptr<Pane> zoomedPane;
        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));

            Log::Comment(L"Zoom the focused pane, which has no siblings on screen then");
            zoomedPane = tab->_activePane;
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            VERIFY_IS_TRUE(tab->IsZoomed());
            VERIFY_IS_FALSE(_hasDragHandle(zoomedPane));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            auto tab = page->_GetTabImpl(page->_tabs.GetAt(0));

            Log::Comment(L"Unzoom, which brings its grab handle back");
            ActionEventArgs eventArgs{};
            page->_HandleTogglePaneZoom(nullptr, eventArgs);
            VERIFY_IS_FALSE(tab->IsZoomed());
            VERIFY_IS_TRUE(_hasDragHandle(zoomedPane));
            verifyDragHandles(tab->_rootPane, true);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            Log::Comment(L"Swap the focused pane with the one on its left");
            SwapPaneArgs args{ FocusDirection::Left };
            ActionEventArgs eventArgs{ args };
            page->_HandleSwapPane(nullptr, eventArgs);
        });
        Sleep(250);

        winrt::com_ptr<winrt::TerminalApp::implementation::Tab> sourceTab;
        std::shared_ptr<Pane> movedPane;
        TestOnUIThread([&]() {
            sourceTab = page->_GetTabImpl(page->_tabs.GetAt(0));
            verifyDragHandles(sourceTab->_rootPane, true);

            Log::Comment(L"Move the pane in the bottom right corner to a new tab, where it has no siblings");
            movedPane = sourceTab->_rootPane->_secondChild->_secondChild;
            VERIFY_IS_TRUE(page->_MovePaneToNewTab(sourceTab, movedPane));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(2u, page->_tabs.Size());
            const auto newTab = page->_GetTabImpl(page->_tabs.GetAt(1));
            VERIFY_IS_TRUE(newTab->_rootPane == movedPane);
            VERIFY_IS_FALSE(_hasDragHandle(movedPane));

            Log::Comment(L"The pane next to it took its place, which still has siblings");
            VERIFY_ARE_EQUAL(3, sourceTab->GetLeafPaneCount());
            verifyDragHandles(sourceTab->_rootPane, true);

            Log::Comment(L"Move it back, which gives it siblings again");
            VERIFY_IS_TRUE(page->_MovePaneToTab(newTab, movedPane, sourceTab, PaneAttachTarget{}));
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(1u, page->_tabs.Size());
            VERIFY_ARE_EQUAL(4, sourceTab->GetLeafPaneCount());
            VERIFY_IS_TRUE(_hasDragHandle(movedPane));
            verifyDragHandles(sourceTab->_rootPane, true);

            Log::Comment(L"Close the focused pane");
            ActionEventArgs eventArgs{};
            page->_HandleClosePane(nullptr, eventArgs);
        });
        Sleep(250);

        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(3, sourceTab->GetLeafPaneCount());
            verifyDragHandles(sourceTab->_rootPane, true);
        });
    }

    void TabTests::NextMRUTab()
    {
        // This is a test for GH#8025 - we want to make sure that MRU tab
        // ordering works correctly and that in-order/disabled switching works.
        //
        // Note: We test MRU ordering directly rather than going through the
        // command palette tab switcher, because the palette's anchor key
        // handling auto-dismisses when no modifier keys are held (which we
        // can't simulate in the test environment).

        auto page = _commonSetup();

        Log::Comment(L"Create Tab[1]");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        Log::Comment(L"Create Tab[2]");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 2 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(3u, page->_tabs.Size());

        Log::Comment(L"Create Tab[3]");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 3 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(4u, page->_tabs.Size());

        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(3u, focusedIndex, L"Verify Tab[3] is focused");
        });

        Log::Comment(L"Select Tab[1]");
        TestOnUIThread([&page]() {
            page->_SelectTab(1);
        });

        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(1u, focusedIndex, L"Verify Tab[1] is focused");
        });

        // MRU order should now be: Tab[1], Tab[3], Tab[2], Tab[0]
        // Verify the MRU list directly.
        Log::Comment(L"Verify MRU order: MRU[0]=Tab[1], MRU[1]=Tab[3]");
        TestOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(4u, page->_mruTabs.Size());
            uint32_t mruIdx;
            page->_tabs.IndexOf(page->_mruTabs.GetAt(0), mruIdx);
            VERIFY_ARE_EQUAL(1u, mruIdx, L"MRU[0] should be Tab[1] (most recent)");
            page->_tabs.IndexOf(page->_mruTabs.GetAt(1), mruIdx);
            VERIFY_ARE_EQUAL(3u, mruIdx, L"MRU[1] should be Tab[3] (last tab added)");
        });

        Log::Comment(L"Select MRU[1]=Tab[3] directly");
        TestOnUIThread([&page]() {
            // The next MRU tab after Tab[1] is Tab[3]
            uint32_t nextMruIdx;
            page->_tabs.IndexOf(page->_mruTabs.GetAt(1), nextMruIdx);
            page->_SelectTab(nextMruIdx);
        });

        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(3u, focusedIndex, L"Verify Tab[3] is focused");
        });

        Log::Comment(L"Select MRU[1]=Tab[1] directly");
        TestOnUIThread([&page]() {
            uint32_t nextMruIdx;
            page->_tabs.IndexOf(page->_mruTabs.GetAt(1), nextMruIdx);
            page->_SelectTab(nextMruIdx);
        });

        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(1u, focusedIndex, L"Verify Tab[1] is focused");
        });

        // The Disabled tab switcher mode uses direct index-based switching
        // without the command palette, so it works in the test environment.
        Log::Comment(L"Change the tab switch order to not use the tab switcher (which is in-order always)");
        page->_settings.WindowSettingsDefaults().TabSwitcherMode(TabSwitcherMode::Disabled);

        Log::Comment(L"Switch to the next in-order tab: Tab[2]");
        TestOnUIThread([&page]() {
            page->_SelectNextTab(true, nullptr);
        });
        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(2u, focusedIndex, L"Verify Tab[2] is focused");
        });

        Log::Comment(L"Switch to the next in-order tab: Tab[3]");
        TestOnUIThread([&page]() {
            page->_SelectNextTab(true, nullptr);
        });
        TestOnUIThread([&page]() {
            auto focusedIndex = page->_GetFocusedTabIndex().value_or(-1);
            VERIFY_ARE_EQUAL(3u, focusedIndex, L"Verify Tab[3] is focused");
        });
    }

    void TabTests::VerifyCommandPaletteTabSwitcherOrder()
    {
        // This is a test for GH#8188 - we want to make sure that the MRU
        // ordering is correctly maintained as tabs are selected.
        //
        // Note: We verify MRU ordering directly rather than going through
        // the command palette tab switcher, because the palette's anchor key
        // handling auto-dismisses when no modifier keys are held (which we
        // can't simulate in the test environment).

        auto page = _commonSetup();

        Log::Comment(L"Create 3 additional tabs");
        RunOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
            page->_OpenNewTab(newTerminalArgs);
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(4u, page->_mruTabs.Size());

        Log::Comment(L"give alphabetical names to all tabs");
        TestOnUIThread([&page]() {
            page->_GetTabImpl(page->_tabs.GetAt(0))->Title(L"a");
        });
        TestOnUIThread([&page]() {
            page->_GetTabImpl(page->_tabs.GetAt(1))->Title(L"b");
        });
        TestOnUIThread([&page]() {
            page->_GetTabImpl(page->_tabs.GetAt(2))->Title(L"c");
        });
        TestOnUIThread([&page]() {
            page->_GetTabImpl(page->_tabs.GetAt(3))->Title(L"d");
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Sanity check the titles of our tabs are what we set them to.");

            VERIFY_ARE_EQUAL(L"a", page->_tabs.GetAt(0).Title());
            VERIFY_ARE_EQUAL(L"b", page->_tabs.GetAt(1).Title());
            VERIFY_ARE_EQUAL(L"c", page->_tabs.GetAt(2).Title());
            VERIFY_ARE_EQUAL(L"d", page->_tabs.GetAt(3).Title());

            // MRU order after creating Tab[0]-Tab[3]: MRU[0]=Tab[3], MRU[3]=Tab[0]
            VERIFY_ARE_EQUAL(L"d", page->_mruTabs.GetAt(0).Title());
            VERIFY_ARE_EQUAL(L"c", page->_mruTabs.GetAt(1).Title());
            VERIFY_ARE_EQUAL(L"b", page->_mruTabs.GetAt(2).Title());
            VERIFY_ARE_EQUAL(L"a", page->_mruTabs.GetAt(3).Title());
        });

        Log::Comment(L"Select Tab[0] through Tab[3] to establish MRU order");
        RunOnUIThread([&page]() {
            page->_UpdatedSelectedTab(page->_tabs.GetAt(0));
            page->_UpdatedSelectedTab(page->_tabs.GetAt(1));
            page->_UpdatedSelectedTab(page->_tabs.GetAt(2));
            page->_UpdatedSelectedTab(page->_tabs.GetAt(3));
        });

        Log::Comment(L"Verify MRU order: MRU[0]='d', MRU[1]='c', MRU[2]='b', MRU[3]='a'");
        VERIFY_ARE_EQUAL(4u, page->_mruTabs.Size());
        VERIFY_ARE_EQUAL(L"d", page->_mruTabs.GetAt(0).Title());
        VERIFY_ARE_EQUAL(L"c", page->_mruTabs.GetAt(1).Title());
        VERIFY_ARE_EQUAL(L"b", page->_mruTabs.GetAt(2).Title());
        VERIFY_ARE_EQUAL(L"a", page->_mruTabs.GetAt(3).Title());

        Log::Comment(L"Select Tab[2]='c' (MRU[1] after 'd')");
        TestOnUIThread([&page]() {
            page->_SelectTab(2);
        });

        Log::Comment(L"Verify MRU order updated: MRU[0]='c', MRU[1]='d', MRU[2]='b', MRU[3]='a'");
        TestOnUIThread([&page]() {
            VERIFY_ARE_EQUAL(L"c", page->_mruTabs.GetAt(0).Title());
            VERIFY_ARE_EQUAL(L"d", page->_mruTabs.GetAt(1).Title());
            VERIFY_ARE_EQUAL(L"b", page->_mruTabs.GetAt(2).Title());
            VERIFY_ARE_EQUAL(L"a", page->_mruTabs.GetAt(3).Title());
        });
    }

    void TabTests::TestWindowRenameSuccessful()
    {
        BEGIN_TEST_METHOD_PROPERTIES()
            TEST_METHOD_PROPERTY(L"IsolationLevel", L"Method")
        END_TEST_METHOD_PROPERTIES()

        auto page = _commonSetup();
        page->RenameWindowRequested([&page, this](auto&&, const winrt::TerminalApp::RenameWindowRequestedArgs args) {
            // In the real terminal, this would bounce up to the monarch and
            // come back down. Instead, immediately call back and set the name.
            //
            // This replicates how TerminalWindow works
            _windowProperties->WindowName(args.ProposedName());
        });

        auto windowNameChanged = false;
        _windowProperties->PropertyChanged([&page, &windowNameChanged](auto&&, const winrt::WUX::Data::PropertyChangedEventArgs& args) mutable {
            if (args.PropertyName() == L"WindowNameForDisplay")
            {
                windowNameChanged = true;
            }
        });

        TestOnUIThread([&page]() {
            page->_RequestWindowRename(winrt::hstring{ L"Foo" });
        });
        TestOnUIThread([&]() {
            VERIFY_ARE_EQUAL(L"Foo", page->WindowProperties().WindowName());
            VERIFY_IS_TRUE(windowNameChanged,
                           L"The window name should have changed, and we should have raised a notification that WindowNameForDisplay changed");
        });
    }
    void TabTests::TestWindowRenameFailure()
    {
        BEGIN_TEST_METHOD_PROPERTIES()
            TEST_METHOD_PROPERTY(L"IsolationLevel", L"Method")
        END_TEST_METHOD_PROPERTIES()

        auto page = _commonSetup();
        auto windowNameChanged = false;

        page->PropertyChanged([&page, &windowNameChanged](auto&&, const winrt::WUX::Data::PropertyChangedEventArgs& args) mutable {
            if (args.PropertyName() == L"WindowNameForDisplay")
            {
                windowNameChanged = true;
            }
        });

        TestOnUIThread([&page]() {
            page->_RequestWindowRename(winrt::hstring{ L"Foo" });
        });
        TestOnUIThread([&]() {
            VERIFY_IS_FALSE(windowNameChanged,
                            L"The window name should not have changed, we should have rejected the change.");
        });
    }

    void TabTests::TestPreviewCommitScheme()
    {
        Log::Comment(L"Preview a color scheme. Make sure it's applied, then committed accordingly");

        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff0c0c0c }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate previewing the SetColorScheme action");
            SetColorSchemeArgs args{ L"Vintage" };
            ActionAndArgs actionAndArgs{ ShortcutAction::SetColorScheme, args };
            page->_PreviewAction(actionAndArgs);
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed to the preview");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff000000 }, backgroundColor);

            // And we should have stored a function to revert the change.
            VERIFY_ARE_EQUAL(1u, page->_restorePreviewFuncs.size());
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate committing the SetColorScheme action");

            SetColorSchemeArgs args{ L"Vintage" };
            page->_EndPreview();
            page->_HandleSetColorScheme(nullptr, ActionEventArgs{ args });
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff000000 }, backgroundColor);

            // After preview there should be no more restore functions to execute.
            VERIFY_ARE_EQUAL(0u, page->_restorePreviewFuncs.size());
        });

        Log::Comment(L"Sleep to let events propagate");
        // If you don't do this, we will _sometimes_ crash as we're tearing down
        // the control from this test as we start the next one. We crash
        // somewhere in the CursorPositionChanged handler. It's annoying, but
        // this works.
        Sleep(250);
    }

    void TabTests::TestPreviewDismissScheme()
    {
        Log::Comment(L"Preview a color scheme. Make sure it's applied, then dismissed accordingly");

        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff0c0c0c }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate previewing the SetColorScheme action");
            SetColorSchemeArgs args{ L"Vintage" };
            ActionAndArgs actionAndArgs{ ShortcutAction::SetColorScheme, args };
            page->_PreviewAction(actionAndArgs);
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed to the preview");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff000000 }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate dismissing the SetColorScheme action");
            page->_EndPreview();
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be the same as it originally was");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff0c0c0c }, backgroundColor);
        });
        Log::Comment(L"Sleep to let events propagate");
        Sleep(250);
    }

    void TabTests::TestPreviewSchemeWhilePreviewing()
    {
        Log::Comment(L"Preview a color scheme, then preview another scheme. ");

        Log::Comment(L"Preview a color scheme. Make sure it's applied, then committed accordingly");

        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff0c0c0c }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate previewing the SetColorScheme action");
            SetColorSchemeArgs args{ L"Vintage" };
            page->_PreviewColorScheme(args);
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed to the preview");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff000000 }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Now, preview another scheme");
            SetColorSchemeArgs args{ L"One Half Light" };
            page->_PreviewColorScheme(args);
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed to the preview");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xffFAFAFA }, backgroundColor);
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Emulate committing the SetColorScheme action");

            SetColorSchemeArgs args{ L"One Half Light" };
            page->_EndPreview();
            page->_HandleSetColorScheme(nullptr, ActionEventArgs{ args });
        });

        TestOnUIThread([&page, this]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"Color should be changed");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xffFAFAFA }, backgroundColor);
        });
        Log::Comment(L"Sleep to let events propagate");
        Sleep(250);
    }

    void TabTests::TestClampSwitchToTab()
    {
        Log::Comment(L"Test that switching to a tab index higher than the number of tabs just clamps to the last tab.");

        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        Log::Comment(L"Create a second tab");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 1 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        Log::Comment(L"Create a third tab");
        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 2 };
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(3u, page->_tabs.Size());

        TestOnUIThread([&page]() {
            auto focusedTabIndexOpt{ page->_GetFocusedTabIndex() };
            VERIFY_IS_TRUE(focusedTabIndexOpt.has_value());
            VERIFY_ARE_EQUAL(2u, focusedTabIndexOpt.value());
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Switch to the first tab");
            page->_SelectTab(0);
        });

        TestOnUIThread([&page]() {
            auto focusedTabIndexOpt{ page->_GetFocusedTabIndex() };

            VERIFY_IS_TRUE(focusedTabIndexOpt.has_value());
            VERIFY_ARE_EQUAL(0u, focusedTabIndexOpt.value());
        });

        TestOnUIThread([&page]() {
            Log::Comment(L"Switch to the tab 6, which is greater than number of tabs. This should switch to the third tab");
            page->_SelectTab(6);
        });

        TestOnUIThread([&page]() {
            auto focusedTabIndexOpt{ page->_GetFocusedTabIndex() };
            VERIFY_IS_TRUE(focusedTabIndexOpt.has_value());
            VERIFY_ARE_EQUAL(2u, focusedTabIndexOpt.value());
        });
    }

    void TabTests::TestNewTabArgsOverrideProfileSettings()
    {
        Log::Comment(L"GH#20749: Settings from NewTerminalArgs should not be "
                     L"replaced with the profile's settings when the tab is initialized.");

        auto page = _commonSetup();
        VERIFY_IS_NOT_NULL(page);

        TestOnUIThread([&page]() {
            NewTerminalArgs newTerminalArgs{ 0 };
            newTerminalArgs.ColorScheme(L"Vintage");
            page->_OpenNewTab(newTerminalArgs);
        });
        VERIFY_ARE_EQUAL(2u, page->_tabs.Size());

        TestOnUIThread([&page]() {
            const auto& activeControl{ page->_GetActiveControl() };
            VERIFY_IS_NOT_NULL(activeControl);

            Log::Comment(L"The new tab should use the scheme from the args, not the profile");
            const til::color backgroundColor{ activeControl.BackgroundColor() };
            VERIFY_ARE_EQUAL(til::color{ 0xff000000 }, backgroundColor);
        });
        Log::Comment(L"Sleep to let events propagate");
        Sleep(250);
    }
}
